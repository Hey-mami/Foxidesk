package web

import (
	"crypto/hmac"
	"crypto/rand"
	"crypto/sha256"
	"embed"
	"encoding/base32"
	"encoding/hex"
	"errors"
	"html/template"
	"net/http"
	"strconv"
	"strings"
	"time"

	"foxidesk/server/internal/auth"
	"foxidesk/server/internal/brand"
	"foxidesk/server/internal/store"
)

//go:embed templates/*.html static/style.css
var assets embed.FS

const sessionCookie = "__Host-fd_session"

var pageNames = []string{"kayit", "giris", "totp", "totp_kurulum", "parola", "konsol", "teknisyenler", "kodlar", "cihazlar", "hata"}

func loadPages() (map[string]*template.Template, error) {
	funcs := template.FuncMap{
		"tarih": func(t time.Time) string { return t.UTC().Format("02.01.2006 15:04") + " UTC" },
		"tarihp": func(t *time.Time) string {
			if t == nil {
				return "—"
			}
			return t.UTC().Format("02.01.2006 15:04") + " UTC"
		},
		"kisa": func(s string) string {
			if len(s) > 16 {
				return s[:16] + "…"
			}
			return s
		},
	}
	out := map[string]*template.Template{}
	for _, p := range pageNames {
		t, err := template.New("layout.html").Funcs(funcs).ParseFS(assets, "templates/layout.html", "templates/"+p+".html")
		if err != nil {
			return nil, err
		}
		out[p] = t
	}
	return out, nil
}

// pageData is passed to every template.
type pageData struct {
	Product string
	Title   string
	CSRF    string
	User    *store.User
	Firm    *store.Firm
	Owner   bool
	Error   string
	Notice  string
	Form    map[string]string

	Techs        []store.User
	NewPassword  string
	NewTechEmail string
	Codes        []codeView
	NewCode      string
	Devices      []store.Device
	TOTPSecret   string
	TOTPURI      string
	CAHash       string
}

type codeView struct {
	store.EnrollCode
	Status string
}

func (s *Server) render(w http.ResponseWriter, status int, page string, d pageData) {
	d.Product = brand.ProductName
	w.Header().Set("Content-Type", "text/html; charset=utf-8")
	w.WriteHeader(status)
	if err := s.pages[page].Execute(w, d); err != nil {
		s.log.Error("template_failed", "page", page, "err", err.Error())
	}
}

func (s *Server) renderErr(w http.ResponseWriter, status int, msg string) {
	s.render(w, status, "hata", pageData{Title: "Hata", Error: msg})
}

func redirect(w http.ResponseWriter, r *http.Request, to string) {
	http.Redirect(w, r, to, http.StatusSeeOther)
}

func (a *actor) page(title string) pageData {
	return pageData{Title: title, CSRF: a.sess.CSRF, User: &a.user, Firm: &a.firm, Owner: a.isOwner()}
}

func setSessionCookie(w http.ResponseWriter, tok string) {
	http.SetCookie(w, &http.Cookie{Name: sessionCookie, Value: tok, Path: "/",
		Secure: true, HttpOnly: true, SameSite: http.SameSiteStrictMode})
}

func clearSessionCookie(w http.ResponseWriter) {
	http.SetCookie(w, &http.Cookie{Name: sessionCookie, Value: "", Path: "/", MaxAge: -1,
		Secure: true, HttpOnly: true, SameSite: http.SameSiteStrictMode})
}

func cookieToken(r *http.Request) string {
	c, err := r.Cookie(sessionCookie)
	if err != nil {
		return ""
	}
	return c.Value
}

func isSafeMethod(m string) bool { return m == http.MethodGet || m == http.MethodHead }

func (s *Server) registerConsole() {
	s.handle("GET /static/style.css", s.serveCSS)
	s.handle("GET /{$}", s.webRoot)
	s.handle("GET /kayit", s.signupForm)
	s.handle("POST /kayit", s.signupPost)
	s.handle("GET /giris", s.loginForm)
	s.handle("POST /giris", s.loginPost)
	s.handle("GET /giris/2fa", s.pre(auth.StageNeedTOTP, s.totpForm))
	s.handle("POST /giris/2fa", s.pre(auth.StageNeedTOTP, s.totpPost))
	s.handle("GET /2fa-kurulum", s.pre(auth.StageNeedEnroll, s.enrollTOTPForm))
	s.handle("POST /2fa-kurulum", s.pre(auth.StageNeedEnroll, s.enrollTOTPPost))
	s.handle("POST /cikis", s.logoutPost)
	s.handle("GET /konsol", s.webAuth(false, s.dashboard))
	s.handle("GET /parola", s.webAuth(false, s.passwordForm))
	s.handle("POST /parola", s.webAuth(false, s.passwordPost))
	s.handle("GET /teknisyenler", s.webAuth(true, s.techList))
	s.handle("POST /teknisyenler", s.webAuth(true, s.techCreate))
	s.handle("POST /teknisyenler/{id}/devre-disi", s.webAuth(true, s.techDisable))
	s.handle("POST /teknisyenler/{id}/etkinlestir", s.webAuth(true, s.techEnable))
	s.handle("GET /kayit-kodlari", s.webAuth(true, s.codeList))
	s.handle("POST /kayit-kodlari", s.webAuth(true, s.codeCreate))
	s.handle("POST /kayit-kodlari/{id}/iptal", s.webAuth(true, s.codeRevoke))
	s.handle("GET /cihazlar", s.webAuth(false, s.deviceList))
	s.handle("POST /cihazlar/{id}/sil", s.webAuth(true, s.deviceDelete))
}

// webAuth requires a full web session; state-changing requests also need
// the session's CSRF token in the "csrf" form field.
func (s *Server) webAuth(ownerOnly bool, h func(http.ResponseWriter, *http.Request, *actor)) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		tok := cookieToken(r)
		sess, ok := s.sessions.Get(tok, auth.KindWeb, s.now())
		if !ok || sess.Stage != auth.StageFull {
			redirect(w, r, "/giris?m=zaman")
			return
		}
		if !isSafeMethod(r.Method) && !hmac.Equal([]byte(sess.CSRF), []byte(r.PostFormValue("csrf"))) {
			s.log.Warn("csrf_refused", "route", r.Pattern, "user_id", sess.UserID, "ip", clientIP(r))
			s.renderErr(w, http.StatusForbidden, "Form doğrulanamadı (CSRF). Sayfayı yenileyip tekrar deneyin.")
			return
		}
		a, code := s.loadActor(sess.UserID)
		if code != codeOK {
			s.sessions.Delete(tok)
			clearSessionCookie(w)
			if code == codeFirmSuspended {
				s.renderErr(w, http.StatusForbidden, "Firmanız askıya alınmış. Destek ile iletişime geçin.")
				return
			}
			redirect(w, r, "/giris")
			return
		}
		if ownerOnly && !a.isOwner() {
			s.renderErr(w, http.StatusForbidden, "Bu sayfa yalnızca firma sahibi içindir.")
			return
		}
		a.token, a.sess = tok, sess
		if a.user.MustChangePassword && r.URL.Path != "/parola" {
			redirect(w, r, "/parola")
			return
		}
		h(w, r, a)
	}
}

// pre requires a pre-auth web session in exactly the given stage.
func (s *Server) pre(stage auth.Stage, h func(http.ResponseWriter, *http.Request, string, auth.Session, store.User)) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		tok := cookieToken(r)
		sess, ok := s.sessions.Get(tok, auth.KindWeb, s.now())
		if !ok || sess.Stage != stage {
			redirect(w, r, "/giris?m=zaman")
			return
		}
		if !isSafeMethod(r.Method) && !hmac.Equal([]byte(sess.CSRF), []byte(r.PostFormValue("csrf"))) {
			s.renderErr(w, http.StatusForbidden, "Form doğrulanamadı (CSRF). Sayfayı yenileyip tekrar deneyin.")
			return
		}
		u, err := s.st.User(sess.UserID)
		if err != nil || u.Disabled {
			s.sessions.Delete(tok)
			redirect(w, r, "/giris")
			return
		}
		h(w, r, tok, sess, u)
	}
}

func (s *Server) serveCSS(w http.ResponseWriter, r *http.Request) {
	data, _ := assets.ReadFile("static/style.css")
	w.Header().Set("Content-Type", "text/css; charset=utf-8")
	w.Header().Set("Cache-Control", "public, max-age=3600")
	_, _ = w.Write(data)
}

func (s *Server) webRoot(w http.ResponseWriter, r *http.Request) {
	if sess, ok := s.sessions.Get(cookieToken(r), auth.KindWeb, s.now()); ok && sess.Stage == auth.StageFull {
		redirect(w, r, "/konsol")
		return
	}
	redirect(w, r, "/giris")
}

var notices = map[string]string{
	"kayit": "Hesabınız oluşturuldu. Giriş yapın; ilk girişte iki adımlı doğrulamayı (TOTP) kuracaksınız.",
	"cikis": "Çıkış yapıldı.",
	"zaman": "Oturum yok veya süresi doldu. Lütfen giriş yapın.",
}

// --- signup ---

func (s *Server) signupForm(w http.ResponseWriter, r *http.Request) {
	csrf, err := s.ensurePreCookie(w, r)
	if err != nil {
		s.renderErr(w, http.StatusInternalServerError, "İç hata.")
		return
	}
	s.render(w, http.StatusOK, "kayit", pageData{Title: "Firma kaydı", CSRF: csrf})
}

func (s *Server) signupPost(w http.ResponseWriter, r *http.Request) {
	if !s.checkPreCSRF(r) {
		s.renderErr(w, http.StatusForbidden, "Form doğrulanamadı (CSRF). Sayfayı yenileyip tekrar deneyin.")
		return
	}
	csrf, _ := s.ensurePreCookie(w, r)
	form := map[string]string{"firm": r.PostFormValue("firm"), "name": r.PostFormValue("name"), "email": r.PostFormValue("email")}
	fail := func(status int, msg string) {
		s.render(w, status, "kayit", pageData{Title: "Firma kaydı", CSRF: csrf, Error: msg, Form: form})
	}
	ip := clientIP(r)
	now := s.now()
	if !s.signupIP.Allow(ip, now) {
		fail(http.StatusTooManyRequests, "Çok fazla kayıt denemesi. Daha sonra tekrar deneyin.")
		return
	}
	firmName, ok := cleanText(form["firm"], 2, 128)
	if !ok {
		fail(http.StatusBadRequest, "Firma adı 2–128 karakter olmalı ve kontrol karakteri içermemeli.")
		return
	}
	name, ok := cleanText(form["name"], 2, 64)
	if !ok {
		fail(http.StatusBadRequest, "Ad soyad 2–64 karakter olmalı.")
		return
	}
	email, ok := cleanEmail(form["email"])
	if !ok {
		fail(http.StatusBadRequest, "Geçerli bir e-posta adresi girin.")
		return
	}
	pw := r.PostFormValue("password")
	if msg := passwordProblem(pw, r.PostFormValue("password2"), email); msg != "" {
		fail(http.StatusBadRequest, msg)
		return
	}
	hash, err := auth.HashPassword(pw, s.cfg.PBKDF2Iter)
	if err != nil {
		fail(http.StatusInternalServerError, "İç hata.")
		return
	}
	fid, err1 := newID("fm_")
	uid, err2 := newID("us_")
	if err1 != nil || err2 != nil {
		fail(http.StatusInternalServerError, "İç hata.")
		return
	}
	err = s.st.CreateFirm(
		store.Firm{ID: fid, Name: firmName, Status: store.FirmActive, CreatedAt: now},
		store.User{ID: uid, FirmID: fid, Email: email, DisplayName: name, Role: store.RoleOwner, Password: hash, CreatedAt: now},
	)
	if errors.Is(err, store.ErrConflict) {
		fail(http.StatusConflict, "Bu e-posta adresi kullanılamıyor.")
		return
	}
	if err != nil {
		s.log.Error("signup_failed", "err", err.Error())
		fail(http.StatusInternalServerError, "İç hata.")
		return
	}
	s.log.Info("firm_created", "firm_id", fid, "user_id", uid, "ip", ip)
	redirect(w, r, "/giris?m=kayit")
}

func passwordProblem(pw, pw2, email string) string {
	if pw != pw2 {
		return "Parolalar eşleşmiyor."
	}
	switch err := auth.CheckPasswordPolicy(pw, email); {
	case err == nil:
		return ""
	case errors.Is(err, auth.ErrPasswordShort):
		return "Parola en az 12 karakter olmalı. Uzun bir cümle iyi bir parola olur."
	case errors.Is(err, auth.ErrPasswordLong):
		return "Parola çok uzun."
	case errors.Is(err, auth.ErrPasswordIsEmail):
		return "Parola e-posta adresiyle aynı olamaz."
	default:
		return "Parola geçersiz karakter içeriyor."
	}
}

// --- login ---

func (s *Server) loginForm(w http.ResponseWriter, r *http.Request) {
	csrf, err := s.ensurePreCookie(w, r)
	if err != nil {
		s.renderErr(w, http.StatusInternalServerError, "İç hata.")
		return
	}
	s.render(w, http.StatusOK, "giris", pageData{Title: "Giriş", CSRF: csrf, Notice: notices[r.URL.Query().Get("m")]})
}

func loginMessage(res loginResult, now time.Time) (int, string) {
	switch res.code {
	case codeRateLimited:
		return http.StatusTooManyRequests, "Bu adresten çok fazla deneme yapıldı. Biraz sonra tekrar deneyin."
	case codeLocked:
		mins := int(res.until.Sub(now).Minutes()) + 1
		return http.StatusTooManyRequests, "Çok fazla hatalı deneme. Hesap " + strconv.Itoa(mins) + " dakika kilitli."
	case codeDisabled:
		return http.StatusForbidden, "Hesabınız devre dışı bırakılmış. Firma yöneticinize başvurun."
	case codeFirmSuspended:
		return http.StatusForbidden, "Firmanız askıya alınmış. Destek ile iletişime geçin."
	default:
		return http.StatusUnauthorized, "E-posta, parola veya doğrulama kodu hatalı."
	}
}

func (s *Server) loginPost(w http.ResponseWriter, r *http.Request) {
	if !s.checkPreCSRF(r) {
		s.renderErr(w, http.StatusForbidden, "Form doğrulanamadı (CSRF). Sayfayı yenileyip tekrar deneyin.")
		return
	}
	csrf, _ := s.ensurePreCookie(w, r)
	email := r.PostFormValue("email")
	if len(email) > 254 || len(r.PostFormValue("password")) > auth.MaxPasswordLen {
		s.render(w, http.StatusBadRequest, "giris", pageData{Title: "Giriş", CSRF: csrf, Error: "Geçersiz giriş."})
		return
	}
	// Never keep a session id across a login (session fixation).
	if old := cookieToken(r); old != "" {
		s.sessions.Delete(old)
	}
	res := s.checkPassword(clientIP(r), email, r.PostFormValue("password"))
	if res.code != codeOK {
		status, msg := loginMessage(res, s.now())
		s.render(w, status, "giris", pageData{Title: "Giriş", CSRF: csrf, Error: msg, Form: map[string]string{"email": email}})
		return
	}
	sess := auth.Session{Kind: auth.KindWeb, Stage: auth.StageNeedTOTP, UserID: res.user.ID}
	next := "/giris/2fa"
	if !res.user.TOTPEnabled {
		secret, err := auth.NewTOTPSecret()
		if err != nil {
			s.renderErr(w, http.StatusInternalServerError, "İç hata.")
			return
		}
		sess.Stage, sess.PendingSecret, next = auth.StageNeedEnroll, secret, "/2fa-kurulum"
	}
	tok, err := s.sessions.New(sess, s.now())
	if err != nil {
		s.renderErr(w, http.StatusServiceUnavailable, "Sunucu meşgul, tekrar deneyin.")
		return
	}
	setSessionCookie(w, tok)
	redirect(w, r, next)
}

func (s *Server) totpForm(w http.ResponseWriter, r *http.Request, tok string, sess auth.Session, u store.User) {
	s.render(w, http.StatusOK, "totp", pageData{Title: "Doğrulama kodu", CSRF: sess.CSRF})
}

// wrongCode counts a wrong code in a pre-auth session and drops the
// session after MaxTOTPAttempts. It reports whether the session survived.
func (s *Server) wrongCode(w http.ResponseWriter, tok string) bool {
	var n int
	s.sessions.Update(tok, func(ss *auth.Session) { ss.Attempts++; n = ss.Attempts })
	if n >= s.cfg.MaxTOTPAttempts {
		s.sessions.Delete(tok)
		clearSessionCookie(w)
		return false
	}
	return true
}

func (s *Server) totpPost(w http.ResponseWriter, r *http.Request, tok string, sess auth.Session, u store.User) {
	res := s.checkTOTP(clientIP(r), u, r.PostFormValue("code"))
	if res.code != codeOK {
		status, msg := loginMessage(res, s.now())
		if res.code == codeInvalid && !s.wrongCode(w, tok) {
			s.render(w, status, "hata", pageData{Title: "Giriş", Error: "Çok fazla hatalı kod. Baştan giriş yapın."})
			return
		}
		s.render(w, status, "totp", pageData{Title: "Doğrulama kodu", CSRF: sess.CSRF, Error: msg})
		return
	}
	s.startFull(w, r, tok, res.user)
}

// startFull replaces the pre-auth session with a new full session (new
// token: no fixation across the privilege change).
func (s *Server) startFull(w http.ResponseWriter, r *http.Request, preTok string, u store.User) {
	s.sessions.Delete(preTok)
	tok, err := s.sessions.New(auth.Session{Kind: auth.KindWeb, Stage: auth.StageFull, UserID: u.ID}, s.now())
	if err != nil {
		s.renderErr(w, http.StatusServiceUnavailable, "Sunucu meşgul, tekrar deneyin.")
		return
	}
	setSessionCookie(w, tok)
	s.log.Info("login_ok", "kind", "web", "user_id", u.ID, "firm_id", u.FirmID, "ip", clientIP(r))
	if u.MustChangePassword {
		redirect(w, r, "/parola")
		return
	}
	redirect(w, r, "/konsol")
}

func (s *Server) enrollTOTPPage(sess auth.Session, u store.User) pageData {
	return pageData{
		Title:      "İki adımlı doğrulama kurulumu",
		CSRF:       sess.CSRF,
		TOTPSecret: auth.TOTPSecretText(sess.PendingSecret),
		TOTPURI:    auth.TOTPURI(brand.ProductName, u.Email, sess.PendingSecret),
	}
}

func (s *Server) enrollTOTPForm(w http.ResponseWriter, r *http.Request, tok string, sess auth.Session, u store.User) {
	s.render(w, http.StatusOK, "totp_kurulum", s.enrollTOTPPage(sess, u))
}

var errAlreadyEnrolled = errors.New("already enrolled")

func (s *Server) enrollTOTPPost(w http.ResponseWriter, r *http.Request, tok string, sess auth.Session, u store.User) {
	now := s.now()
	d := s.enrollTOTPPage(sess, u)
	if !s.loginIP.Allow(clientIP(r), now) {
		d.Error = "Bu adresten çok fazla deneme yapıldı. Biraz sonra tekrar deneyin."
		s.render(w, http.StatusTooManyRequests, "totp_kurulum", d)
		return
	}
	step, ok := auth.VerifyTOTP(sess.PendingSecret, r.PostFormValue("code"), now, 0)
	if !ok {
		if !s.wrongCode(w, tok) {
			s.render(w, http.StatusUnauthorized, "hata", pageData{Title: "Giriş", Error: "Çok fazla hatalı kod. Baştan giriş yapın."})
			return
		}
		d.Error = "Kod hatalı. Telefonunuzun saatinin doğru olduğundan emin olun."
		s.render(w, http.StatusUnauthorized, "totp_kurulum", d)
		return
	}
	nu, err := s.st.UpdateUser(u.ID, func(cur *store.User) error {
		if cur.TOTPEnabled {
			return errAlreadyEnrolled
		}
		cur.TOTPSecret, cur.TOTPEnabled, cur.TOTPLastStep = sess.PendingSecret, true, step
		return nil
	})
	if err != nil {
		s.sessions.Delete(tok)
		redirect(w, r, "/giris")
		return
	}
	s.log.Info("totp_enrolled", "user_id", u.ID, "firm_id", u.FirmID)
	s.startFull(w, r, tok, nu)
}

func (s *Server) logoutPost(w http.ResponseWriter, r *http.Request) {
	tok := cookieToken(r)
	if sess, ok := s.sessions.Get(tok, auth.KindWeb, s.now()); ok {
		if !hmac.Equal([]byte(sess.CSRF), []byte(r.PostFormValue("csrf"))) {
			s.renderErr(w, http.StatusForbidden, "Form doğrulanamadı (CSRF).")
			return
		}
		s.sessions.Delete(tok)
	}
	clearSessionCookie(w)
	redirect(w, r, "/giris?m=cikis")
}

// --- console pages ---

func (s *Server) dashboard(w http.ResponseWriter, r *http.Request, a *actor) {
	d := a.page("Konsol")
	d.CAHash = s.ca.SPKIHashHex()
	s.render(w, http.StatusOK, "konsol", d)
}

func (s *Server) passwordForm(w http.ResponseWriter, r *http.Request, a *actor) {
	d := a.page("Parola değiştir")
	if a.user.MustChangePassword {
		d.Notice = "Devam etmeden önce size verilen geçici parolayı değiştirin."
	}
	s.render(w, http.StatusOK, "parola", d)
}

func (s *Server) passwordPost(w http.ResponseWriter, r *http.Request, a *actor) {
	d := a.page("Parola değiştir")
	now := s.now()
	key := lockKey(a.user.Email)
	if until, locked := s.lockout.Locked(key, now); locked {
		_, d.Error = loginMessage(loginResult{code: codeLocked, until: until}, now)
		s.render(w, http.StatusTooManyRequests, "parola", d)
		return
	}
	if !auth.VerifyPassword(r.PostFormValue("current"), a.user.Password) {
		s.loginFailed(key, clientIP(r), a.user.ID, "password_change", now)
		d.Error = "Mevcut parola hatalı."
		s.render(w, http.StatusUnauthorized, "parola", d)
		return
	}
	pw := r.PostFormValue("password")
	if msg := passwordProblem(pw, r.PostFormValue("password2"), a.user.Email); msg != "" {
		d.Error = msg
		s.render(w, http.StatusBadRequest, "parola", d)
		return
	}
	if pw == r.PostFormValue("current") {
		d.Error = "Yeni parola eskisiyle aynı olamaz."
		s.render(w, http.StatusBadRequest, "parola", d)
		return
	}
	hash, err := auth.HashPassword(pw, s.cfg.PBKDF2Iter)
	if err != nil {
		s.renderErr(w, http.StatusInternalServerError, "İç hata.")
		return
	}
	nu, err := s.st.UpdateUser(a.user.ID, func(u *store.User) error {
		u.Password, u.MustChangePassword = hash, false
		return nil
	})
	if err != nil {
		s.renderErr(w, http.StatusInternalServerError, "İç hata.")
		return
	}
	// Other browsers and app tokens of this user are logged out.
	s.sessions.DeleteUser(a.user.ID, a.token)
	s.log.Info("password_changed", "user_id", a.user.ID, "firm_id", a.firm.ID)
	a.user = nu
	d = a.page("Parola değiştir")
	d.Notice = "Parolanız değiştirildi. Diğer oturumlarınız kapatıldı."
	s.render(w, http.StatusOK, "parola", d)
}

// --- technicians ---

func (s *Server) techPage(a *actor) (pageData, error) {
	d := a.page("Teknisyenler")
	users, err := s.st.Users(a.firm.ID)
	d.Techs = users
	return d, err
}

func (s *Server) techList(w http.ResponseWriter, r *http.Request, a *actor) {
	d, err := s.techPage(a)
	if err != nil {
		s.renderErr(w, http.StatusInternalServerError, "İç hata.")
		return
	}
	s.render(w, http.StatusOK, "teknisyenler", d)
}

// tempPassword: 120 random bits as 24 base32 characters in groups of 4.
func tempPassword() (string, error) {
	b := make([]byte, 15)
	if _, err := rand.Read(b); err != nil {
		return "", err
	}
	s := strings.ToLower(base32.StdEncoding.EncodeToString(b))
	var out strings.Builder
	for i := 0; i < len(s); i += 4 {
		if i > 0 {
			out.WriteByte('-')
		}
		out.WriteString(s[i : i+4])
	}
	return out.String(), nil
}

func (s *Server) techCreate(w http.ResponseWriter, r *http.Request, a *actor) {
	d, err := s.techPage(a)
	if err != nil {
		s.renderErr(w, http.StatusInternalServerError, "İç hata.")
		return
	}
	d.Form = map[string]string{"name": r.PostFormValue("name"), "email": r.PostFormValue("email")}
	fail := func(status int, msg string) {
		d.Error = msg
		s.render(w, status, "teknisyenler", d)
	}
	if len(d.Techs) >= s.cfg.MaxUsersPerFirm {
		fail(http.StatusConflict, "Kullanıcı sınırına ulaşıldı.")
		return
	}
	name, ok := cleanText(d.Form["name"], 2, 64)
	if !ok {
		fail(http.StatusBadRequest, "Ad soyad 2–64 karakter olmalı.")
		return
	}
	email, ok := cleanEmail(d.Form["email"])
	if !ok {
		fail(http.StatusBadRequest, "Geçerli bir e-posta adresi girin.")
		return
	}
	pw, err := tempPassword()
	if err != nil {
		fail(http.StatusInternalServerError, "İç hata.")
		return
	}
	hash, err := auth.HashPassword(pw, s.cfg.PBKDF2Iter)
	if err != nil {
		fail(http.StatusInternalServerError, "İç hata.")
		return
	}
	uid, err := newID("us_")
	if err != nil {
		fail(http.StatusInternalServerError, "İç hata.")
		return
	}
	err = s.st.CreateUser(store.User{ID: uid, FirmID: a.firm.ID, Email: email, DisplayName: name, Role: store.RoleTechnician,
		Password: hash, MustChangePassword: true, CreatedAt: s.now()})
	if errors.Is(err, store.ErrConflict) {
		fail(http.StatusConflict, "Bu e-posta adresi kullanılamıyor.")
		return
	}
	if err != nil {
		fail(http.StatusInternalServerError, "İç hata.")
		return
	}
	s.log.Info("technician_created", "user_id", uid, "firm_id", a.firm.ID, "by", a.user.ID)
	d, _ = s.techPage(a)
	d.NewPassword, d.NewTechEmail = pw, email
	s.render(w, http.StatusOK, "teknisyenler", d)
}

// firmTechnician returns a user of the caller's firm, or false (→ 404).
func (s *Server) firmUser(a *actor, id string) (store.User, bool) {
	u, err := s.st.User(id)
	if err != nil || u.FirmID != a.firm.ID {
		return store.User{}, false
	}
	return u, true
}

func (s *Server) setTechDisabled(w http.ResponseWriter, r *http.Request, a *actor, disabled bool) {
	u, ok := s.firmUser(a, r.PathValue("id"))
	if !ok {
		s.renderErr(w, http.StatusNotFound, "Kullanıcı bulunamadı.")
		return
	}
	if u.Role != store.RoleTechnician {
		s.renderErr(w, http.StatusForbidden, "Firma sahibi devre dışı bırakılamaz.")
		return
	}
	if _, err := s.st.UpdateUser(u.ID, func(cur *store.User) error { cur.Disabled = disabled; return nil }); err != nil {
		s.renderErr(w, http.StatusInternalServerError, "İç hata.")
		return
	}
	if disabled {
		s.sessions.DeleteUser(u.ID, "")
	}
	s.log.Info("technician_updated", "user_id", u.ID, "firm_id", a.firm.ID, "disabled", disabled, "by", a.user.ID)
	redirect(w, r, "/teknisyenler")
}

func (s *Server) techDisable(w http.ResponseWriter, r *http.Request, a *actor) {
	s.setTechDisabled(w, r, a, true)
}
func (s *Server) techEnable(w http.ResponseWriter, r *http.Request, a *actor) {
	s.setTechDisabled(w, r, a, false)
}

// --- enrollment codes ---

// Enrollment codes are 16 base32 characters (80 bits), shown as
// XXXX-XXXX-XXXX-XXXX. Only SHA-256 of the normalized code is stored.
const enrollCodeLen = 16

func newEnrollCode() (string, error) {
	b := make([]byte, 10)
	if _, err := rand.Read(b); err != nil {
		return "", err
	}
	s := base32.StdEncoding.EncodeToString(b)
	return s[0:4] + "-" + s[4:8] + "-" + s[8:12] + "-" + s[12:16], nil
}

// normalizeEnrollCode upper-cases and removes '-' and spaces; the result
// must be exactly 16 base32 characters.
func normalizeEnrollCode(c string) (string, bool) {
	if len(c) > 64 {
		return "", false
	}
	c = strings.ToUpper(strings.NewReplacer("-", "", " ", "").Replace(c))
	if len(c) != enrollCodeLen {
		return "", false
	}
	for i := 0; i < len(c); i++ {
		if !(c[i] >= 'A' && c[i] <= 'Z' || c[i] >= '2' && c[i] <= '7') {
			return "", false
		}
	}
	return c, true
}

func enrollCodeHash(normalized string) string {
	h := sha256.Sum256([]byte("foxidesk-enroll-code-v1:" + normalized))
	return hex.EncodeToString(h[:])
}

func (s *Server) codePage(a *actor) (pageData, error) {
	d := a.page("Kayıt kodları")
	codes, err := s.st.EnrollCodes(a.firm.ID)
	now := s.now()
	for _, c := range codes {
		st := "Aktif"
		switch {
		case c.Revoked:
			st = "İptal edildi"
		case c.Uses >= c.MaxUses:
			st = "Tükendi"
		case !now.Before(c.ExpiresAt):
			st = "Süresi doldu"
		}
		d.Codes = append(d.Codes, codeView{EnrollCode: c, Status: st})
	}
	return d, err
}

func (s *Server) codeList(w http.ResponseWriter, r *http.Request, a *actor) {
	d, err := s.codePage(a)
	if err != nil {
		s.renderErr(w, http.StatusInternalServerError, "İç hata.")
		return
	}
	s.render(w, http.StatusOK, "kodlar", d)
}

func (s *Server) codeCreate(w http.ResponseWriter, r *http.Request, a *actor) {
	d, err := s.codePage(a)
	if err != nil {
		s.renderErr(w, http.StatusInternalServerError, "İç hata.")
		return
	}
	d.Form = map[string]string{"label": r.PostFormValue("label"), "uses": r.PostFormValue("uses"), "days": r.PostFormValue("days")}
	fail := func(status int, msg string) {
		d.Error = msg
		s.render(w, status, "kodlar", d)
	}
	if len(d.Codes) >= s.cfg.MaxCodesPerFirm {
		fail(http.StatusConflict, "Kayıt kodu sınırına ulaşıldı.")
		return
	}
	label := ""
	if strings.TrimSpace(d.Form["label"]) != "" {
		var ok bool
		if label, ok = cleanText(d.Form["label"], 1, 64); !ok {
			fail(http.StatusBadRequest, "Etiket en fazla 64 karakter olmalı.")
			return
		}
	}
	uses, err := strconv.Atoi(d.Form["uses"])
	if err != nil || uses < 1 || uses > s.cfg.CodeMaxUses {
		fail(http.StatusBadRequest, "Kullanım sayısı 1–"+strconv.Itoa(s.cfg.CodeMaxUses)+" arasında olmalı.")
		return
	}
	days, err := strconv.Atoi(d.Form["days"])
	if err != nil || days < 1 || days > s.cfg.CodeMaxDays {
		fail(http.StatusBadRequest, "Geçerlilik 1–"+strconv.Itoa(s.cfg.CodeMaxDays)+" gün arasında olmalı.")
		return
	}
	code, err1 := newEnrollCode()
	id, err2 := newID("ec_")
	if err1 != nil || err2 != nil {
		fail(http.StatusInternalServerError, "İç hata.")
		return
	}
	norm, _ := normalizeEnrollCode(code)
	now := s.now()
	err = s.st.CreateEnrollCode(store.EnrollCode{ID: id, FirmID: a.firm.ID, CodeHash: enrollCodeHash(norm), Label: label,
		MaxUses: uses, ExpiresAt: now.Add(time.Duration(days) * 24 * time.Hour), CreatedBy: a.user.ID, CreatedAt: now})
	if err != nil {
		fail(http.StatusInternalServerError, "İç hata.")
		return
	}
	s.log.Info("enroll_code_created", "code_id", id, "firm_id", a.firm.ID, "by", a.user.ID, "max_uses", uses, "days", days)
	d, _ = s.codePage(a)
	d.NewCode = code
	s.render(w, http.StatusOK, "kodlar", d)
}

func (s *Server) codeRevoke(w http.ResponseWriter, r *http.Request, a *actor) {
	c, err := s.st.EnrollCode(r.PathValue("id"))
	if err != nil || c.FirmID != a.firm.ID {
		s.renderErr(w, http.StatusNotFound, "Kayıt kodu bulunamadı.")
		return
	}
	if _, err := s.st.UpdateEnrollCode(c.ID, func(c *store.EnrollCode) error { c.Revoked = true; return nil }); err != nil {
		s.renderErr(w, http.StatusInternalServerError, "İç hata.")
		return
	}
	s.log.Info("enroll_code_revoked", "code_id", c.ID, "firm_id", a.firm.ID, "by", a.user.ID)
	redirect(w, r, "/kayit-kodlari")
}

// --- devices ---

func (s *Server) deviceList(w http.ResponseWriter, r *http.Request, a *actor) {
	d := a.page("Cihazlar")
	ds, err := s.st.Devices(a.firm.ID)
	if err != nil {
		s.renderErr(w, http.StatusInternalServerError, "İç hata.")
		return
	}
	d.Devices = ds
	s.render(w, http.StatusOK, "cihazlar", d)
}

func (s *Server) deviceDelete(w http.ResponseWriter, r *http.Request, a *actor) {
	dev, ok := s.firmDevice(a, r.PathValue("id"))
	if !ok {
		s.renderErr(w, http.StatusNotFound, "Cihaz bulunamadı.")
		return
	}
	if err := s.st.DeleteDevice(dev.ID); err != nil {
		s.renderErr(w, http.StatusNotFound, "Cihaz bulunamadı.")
		return
	}
	s.log.Info("device_deleted", "device_id", dev.ID, "firm_id", a.firm.ID, "user_id", a.user.ID)
	redirect(w, r, "/cihazlar")
}
