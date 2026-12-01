package web

import (
	"bytes"
	"crypto/sha256"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"encoding/pem"
	"errors"
	"io"
	"mime"
	"net/http"
	"strings"
	"time"

	"foxidesk/server/internal/auth"
	"foxidesk/server/internal/ca"
	"foxidesk/server/internal/store"
)

func (s *Server) registerAPI() {
	s.handle("GET /api/v1/ca", s.apiCA)
	s.handle("POST /api/v1/auth/login", s.apiLogin)
	s.handle("POST /api/v1/auth/logout", s.apiAuth(false, s.apiLogout))
	s.handle("GET /api/v1/me", s.apiAuth(false, s.apiMe))
	s.handle("GET /api/v1/tech-cert/nonce", s.apiAuth(false, s.apiTechCertNonce))
	s.handle("POST /api/v1/tech-cert", s.apiAuth(false, s.apiTechCert))
	s.handle("GET /api/v1/technicians", s.apiAuth(true, s.apiTechnicians))
	s.handle("GET /api/v1/devices", s.apiAuth(false, s.apiDevices))
	s.handle("GET /api/v1/devices/{id}", s.apiAuth(false, s.apiDevice))
	s.handle("DELETE /api/v1/devices/{id}", s.apiAuth(true, s.apiDeleteDevice))
	s.handle("GET /api/v1/devices/enroll/nonce", s.apiEnrollNonce)
	s.handle("POST /api/v1/devices/enroll", s.apiEnroll)
}

// --- helpers ---

func writeJSON(w http.ResponseWriter, status int, v any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(v)
}

type apiError struct {
	Error string `json:"error"`
}

func writeErr(w http.ResponseWriter, status int, code string) {
	writeJSON(w, status, apiError{Error: code})
}

var errBadJSON = errors.New("bad json")

// decodeStrict decodes exactly one JSON object with no unknown fields and
// nothing after it.
func decodeStrict(data []byte, v any) error {
	dec := json.NewDecoder(bytes.NewReader(data))
	dec.DisallowUnknownFields()
	if err := dec.Decode(v); err != nil {
		return errBadJSON
	}
	if _, err := dec.Token(); err != io.EOF {
		return errBadJSON
	}
	return nil
}

// readJSON reads a size-limited application/json body.
func readJSON(r *http.Request) ([]byte, error) {
	mt, _, err := mime.ParseMediaType(r.Header.Get("Content-Type"))
	if err != nil || mt != "application/json" {
		return nil, errBadJSON
	}
	return io.ReadAll(r.Body) // r.Body is already a MaxBytesReader
}

func b64(s string, maxLen int) ([]byte, bool) {
	if len(s) > base64.StdEncoding.EncodedLen(maxLen) {
		return nil, false
	}
	b, err := base64.StdEncoding.Strict().DecodeString(s)
	if err != nil || len(b) == 0 || len(b) > maxLen {
		return nil, false
	}
	return b, true
}

func bearer(r *http.Request) string {
	h := r.Header.Get("Authorization")
	const p = "Bearer "
	if len(h) <= len(p) || !strings.EqualFold(h[:len(p)], p) {
		return ""
	}
	return strings.TrimSpace(h[len(p):])
}

// apiAuth authenticates the bearer token. ownerOnly routes refuse
// technicians with 403.
func (s *Server) apiAuth(ownerOnly bool, h func(http.ResponseWriter, *http.Request, *actor)) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		tok := bearer(r)
		sess, ok := s.sessions.Get(tok, auth.KindAPI, s.now())
		if !ok {
			w.Header().Set("WWW-Authenticate", "Bearer")
			writeErr(w, http.StatusUnauthorized, codeUnauthorized)
			return
		}
		a, code := s.loadActor(sess.UserID)
		switch code {
		case codeOK:
		case codeFirmSuspended:
			writeErr(w, http.StatusForbidden, codeFirmSuspended)
			return
		default:
			s.sessions.Delete(tok)
			writeErr(w, http.StatusUnauthorized, codeUnauthorized)
			return
		}
		if ownerOnly && !a.isOwner() {
			writeErr(w, http.StatusForbidden, "forbidden")
			return
		}
		a.token, a.sess = tok, sess
		h(w, r, a)
	}
}

// --- public ---

type caResponse struct {
	Certificate    string `json:"certificate"` // base64 DER
	CertificatePEM string `json:"certificate_pem"`
	SPKISHA256     string `json:"spki_sha256"`
}

func (s *Server) apiCA(w http.ResponseWriter, r *http.Request) {
	writeJSON(w, http.StatusOK, caResponse{
		Certificate:    base64.StdEncoding.EncodeToString(s.ca.Cert().Raw),
		CertificatePEM: string(s.ca.CertPEM()),
		SPKISHA256:     s.ca.SPKIHashHex(),
	})
}

// --- login ---

type loginRequest struct {
	Email    string `json:"email"`
	Password string `json:"password"`
	TOTP     string `json:"totp"`
}

type loginResponse struct {
	AccessToken string    `json:"access_token"`
	TokenType   string    `json:"token_type"`
	ExpiresAt   time.Time `json:"expires_at"`
}

func (s *Server) apiLogin(w http.ResponseWriter, r *http.Request) {
	ip := clientIP(r)
	body, err := readJSON(r)
	var req loginRequest
	if err != nil || decodeStrict(body, &req) != nil || len(req.Email) > 254 || len(req.Password) > auth.MaxPasswordLen {
		writeErr(w, http.StatusBadRequest, "bad_request")
		return
	}
	res := s.checkPassword(ip, req.Email, req.Password)
	if res.code == codeOK {
		switch {
		case !res.user.TOTPEnabled:
			writeErr(w, http.StatusForbidden, "totp_enrollment_required")
			return
		case res.user.MustChangePassword:
			writeErr(w, http.StatusForbidden, "password_change_required")
			return
		}
		res = s.checkTOTP(ip, res.user, req.TOTP)
	}
	switch res.code {
	case codeOK:
	case codeRateLimited:
		w.Header().Set("Retry-After", "60")
		writeErr(w, http.StatusTooManyRequests, codeRateLimited)
		return
	case codeLocked:
		w.Header().Set("Retry-After", fmtRetry(res.until, s.now()))
		writeErr(w, http.StatusTooManyRequests, codeLocked)
		return
	case codeDisabled, codeFirmSuspended:
		writeErr(w, http.StatusForbidden, res.code)
		return
	default:
		writeErr(w, http.StatusUnauthorized, codeInvalid)
		return
	}
	now := s.now()
	tok, err := s.sessions.New(auth.Session{Kind: auth.KindAPI, Stage: auth.StageFull, UserID: res.user.ID}, now)
	if err != nil {
		writeErr(w, http.StatusServiceUnavailable, "unavailable")
		return
	}
	s.log.Info("login_ok", "kind", "api", "user_id", res.user.ID, "firm_id", res.user.FirmID, "ip", ip)
	writeJSON(w, http.StatusOK, loginResponse{AccessToken: tok, TokenType: "Bearer", ExpiresAt: now.Add(s.cfg.Sessions.APIToken)})
}

func (s *Server) apiLogout(w http.ResponseWriter, r *http.Request, a *actor) {
	s.sessions.Delete(a.token)
	w.WriteHeader(http.StatusNoContent)
}

// --- me ---

type userJSON struct {
	ID          string     `json:"id"`
	DisplayName string     `json:"display_name"`
	Email       string     `json:"email"`
	Role        store.Role `json:"role"`
	Disabled    bool       `json:"disabled"`
	TOTPEnabled bool       `json:"totp_enabled"`
}

type firmJSON struct {
	ID       string           `json:"id"`
	Name     string           `json:"name"`
	Verified bool             `json:"verified"`
	Status   store.FirmStatus `json:"status"`
}

func toUserJSON(u store.User) userJSON {
	return userJSON{ID: u.ID, DisplayName: u.DisplayName, Email: u.Email, Role: u.Role, Disabled: u.Disabled, TOTPEnabled: u.TOTPEnabled}
}

func (s *Server) apiMe(w http.ResponseWriter, r *http.Request, a *actor) {
	writeJSON(w, http.StatusOK, map[string]any{
		"user": toUserJSON(a.user),
		"firm": firmJSON{ID: a.firm.ID, Name: a.firm.Name, Verified: a.firm.Verified, Status: a.firm.Status},
	})
}

// --- technician certificate ---

type nonceResponse struct {
	Nonce     string    `json:"nonce"` // base64, 32 bytes
	ExpiresAt time.Time `json:"expires_at"`
}

func (s *Server) apiTechCertNonce(w http.ResponseWriter, r *http.Request, a *actor) {
	now := s.now()
	if !s.certUser.Allow(a.user.ID, now) {
		writeErr(w, http.StatusTooManyRequests, codeRateLimited)
		return
	}
	n, exp, err := s.nonces.issue(ca.LabelTechCert, a.user.ID, now, s.cfg.NonceTTL)
	if err != nil {
		writeErr(w, http.StatusTooManyRequests, codeRateLimited)
		return
	}
	writeJSON(w, http.StatusOK, nonceResponse{Nonce: base64.StdEncoding.EncodeToString(n), ExpiresAt: exp})
}

// popRequest is the common part of tech-cert and enroll requests.
type popInput struct {
	spki, nonce, sig []byte
}

func parsePoP(spki, nonce, sig string) (popInput, bool) {
	var p popInput
	var ok bool
	if p.spki, ok = b64(spki, 256); !ok {
		return p, false
	}
	if p.nonce, ok = b64(nonce, ca.NonceSize); !ok || len(p.nonce) != ca.NonceSize {
		return p, false
	}
	if p.sig, ok = b64(sig, 80); !ok {
		return p, false
	}
	return p, true
}

type techCertRequest struct {
	SPKI      string `json:"spki"`      // base64 SubjectPublicKeyInfo DER (P-256)
	Nonce     string `json:"nonce"`     // base64, from GET /api/v1/tech-cert/nonce
	Signature string `json:"signature"` // base64 DER ECDSA-SHA256 over label||nonce||spki
}

type techCertResponse struct {
	Certificate    string    `json:"certificate"` // base64 DER
	CertificatePEM string    `json:"certificate_pem"`
	CACertificate  string    `json:"ca_certificate"` // base64 DER
	Serial         string    `json:"serial"`         // hex
	NotBefore      time.Time `json:"not_before"`
	NotAfter       time.Time `json:"not_after"`
	FirmVerified   bool      `json:"firm_verified"`
}

func (s *Server) apiTechCert(w http.ResponseWriter, r *http.Request, a *actor) {
	body, err := readJSON(r)
	var req techCertRequest
	if err != nil || decodeStrict(body, &req) != nil {
		writeErr(w, http.StatusBadRequest, "bad_request")
		return
	}
	p, ok := parsePoP(req.SPKI, req.Nonce, req.Signature)
	if !ok {
		writeErr(w, http.StatusBadRequest, "bad_request")
		return
	}
	now := s.now()
	// Consumed before the signature check: one nonce = one attempt.
	if !s.nonces.consume(p.nonce, ca.LabelTechCert, a.user.ID, now) {
		writeErr(w, http.StatusForbidden, "bad_nonce")
		return
	}
	if err := ca.VerifyPoP(ca.LabelTechCert, p.nonce, p.spki, p.sig); err != nil {
		s.log.Warn("tech_cert_refused", "reason", "proof", "user_id", a.user.ID, "firm_id", a.firm.ID)
		writeErr(w, http.StatusForbidden, "bad_proof")
		return
	}
	if !a.user.TOTPEnabled {
		writeErr(w, http.StatusForbidden, "totp_enrollment_required")
		return
	}
	cert, err := s.ca.IssueTechCert(p.spki, ca.TechInfo{
		TechID: a.user.ID, DisplayName: a.user.DisplayName,
		FirmID: a.firm.ID, FirmName: a.firm.Name, FirmVerified: a.firm.Verified,
	}, now)
	if err != nil {
		s.log.Error("tech_cert_failed", "user_id", a.user.ID, "err", err.Error())
		writeErr(w, http.StatusInternalServerError, "internal")
		return
	}
	spkiHash := sha256.Sum256(p.spki)
	s.log.Info("tech_cert_issued", "user_id", a.user.ID, "firm_id", a.firm.ID, "serial", cert.SerialNumber.Text(16),
		"spki_sha256", hex.EncodeToString(spkiHash[:]), "firm_verified", a.firm.Verified, "not_after", cert.NotAfter)
	writeJSON(w, http.StatusOK, techCertResponse{
		Certificate:    base64.StdEncoding.EncodeToString(cert.Raw),
		CertificatePEM: string(pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: cert.Raw})),
		CACertificate:  base64.StdEncoding.EncodeToString(s.ca.Cert().Raw),
		Serial:         cert.SerialNumber.Text(16),
		NotBefore:      cert.NotBefore,
		NotAfter:       cert.NotAfter,
		FirmVerified:   a.firm.Verified,
	})
}

// --- technicians (owner) ---

func (s *Server) apiTechnicians(w http.ResponseWriter, r *http.Request, a *actor) {
	users, err := s.st.Users(a.firm.ID)
	if err != nil {
		writeErr(w, http.StatusInternalServerError, "internal")
		return
	}
	out := make([]userJSON, 0, len(users))
	for _, u := range users {
		out = append(out, toUserJSON(u))
	}
	writeJSON(w, http.StatusOK, map[string]any{"technicians": out})
}

// --- devices ---

type deviceJSON struct {
	ID         string     `json:"id"`
	Name       string     `json:"name"`
	SPKISHA256 string     `json:"spki_sha256"`
	EnrolledAt time.Time  `json:"enrolled_at"`
	LastSeen   *time.Time `json:"last_seen"`
}

func toDeviceJSON(d store.Device) deviceJSON {
	return deviceJSON{ID: d.ID, Name: d.Name, SPKISHA256: d.SPKIHash, EnrolledAt: d.EnrolledAt, LastSeen: d.LastSeen}
}

func (s *Server) apiDevices(w http.ResponseWriter, r *http.Request, a *actor) {
	ds, err := s.st.Devices(a.firm.ID)
	if err != nil {
		writeErr(w, http.StatusInternalServerError, "internal")
		return
	}
	out := make([]deviceJSON, 0, len(ds))
	for _, d := range ds {
		out = append(out, toDeviceJSON(d))
	}
	writeJSON(w, http.StatusOK, map[string]any{"devices": out})
}

// firmDevice returns the device only if it belongs to the caller's firm.
func (s *Server) firmDevice(a *actor, id string) (store.Device, bool) {
	d, err := s.st.Device(id)
	if err != nil || d.FirmID != a.firm.ID {
		return store.Device{}, false
	}
	return d, true
}

func (s *Server) apiDevice(w http.ResponseWriter, r *http.Request, a *actor) {
	d, ok := s.firmDevice(a, r.PathValue("id"))
	if !ok {
		writeErr(w, http.StatusNotFound, "not_found")
		return
	}
	writeJSON(w, http.StatusOK, toDeviceJSON(d))
}

func (s *Server) apiDeleteDevice(w http.ResponseWriter, r *http.Request, a *actor) {
	d, ok := s.firmDevice(a, r.PathValue("id"))
	if !ok {
		writeErr(w, http.StatusNotFound, "not_found")
		return
	}
	if err := s.st.DeleteDevice(d.ID); err != nil {
		writeErr(w, http.StatusNotFound, "not_found")
		return
	}
	s.log.Info("device_deleted", "device_id", d.ID, "firm_id", a.firm.ID, "user_id", a.user.ID)
	w.WriteHeader(http.StatusNoContent)
}

// --- device enrollment (unauthenticated; the code is the credential) ---

func (s *Server) apiEnrollNonce(w http.ResponseWriter, r *http.Request) {
	now := s.now()
	if !s.enrollIP.Allow(clientIP(r), now) {
		writeErr(w, http.StatusTooManyRequests, codeRateLimited)
		return
	}
	n, exp, err := s.nonces.issue(ca.LabelEnroll, "", now, s.cfg.NonceTTL)
	if err != nil {
		writeErr(w, http.StatusServiceUnavailable, "unavailable")
		return
	}
	writeJSON(w, http.StatusOK, nonceResponse{Nonce: base64.StdEncoding.EncodeToString(n), ExpiresAt: exp})
}

type enrollRequest struct {
	Code      string `json:"code"`
	SPKI      string `json:"spki"`
	Nonce     string `json:"nonce"`
	Signature string `json:"signature"`
	Name      string `json:"name"`
}

type enrollInput struct {
	codeHash string
	name     string
	pop      popInput
}

// parseEnrollRequest decodes and validates an enrollment body. It is the
// fuzz target (FuzzParseEnrollRequest).
func parseEnrollRequest(body []byte) (enrollInput, error) {
	var req enrollRequest
	if err := decodeStrict(body, &req); err != nil {
		return enrollInput{}, err
	}
	code, ok := normalizeEnrollCode(req.Code)
	if !ok {
		return enrollInput{}, errBadJSON
	}
	p, ok := parsePoP(req.SPKI, req.Nonce, req.Signature)
	if !ok {
		return enrollInput{}, errBadJSON
	}
	name := "Cihaz"
	if strings.TrimSpace(req.Name) != "" {
		if name, ok = cleanText(req.Name, 1, 64); !ok {
			return enrollInput{}, errBadJSON
		}
	}
	return enrollInput{codeHash: enrollCodeHash(code), name: name, pop: p}, nil
}

type enrollResponse struct {
	DeviceID     string `json:"device_id"`
	FirmID       string `json:"firm_id"`
	FirmName     string `json:"firm_name"`
	FirmVerified bool   `json:"firm_verified"`
}

func (s *Server) apiEnroll(w http.ResponseWriter, r *http.Request) {
	ip := clientIP(r)
	now := s.now()
	if !s.enrollIP.Allow(ip, now) {
		writeErr(w, http.StatusTooManyRequests, codeRateLimited)
		return
	}
	body, err := readJSON(r)
	if err != nil {
		writeErr(w, http.StatusBadRequest, "bad_request")
		return
	}
	in, err := parseEnrollRequest(body)
	if err != nil {
		writeErr(w, http.StatusBadRequest, "bad_request")
		return
	}
	if !s.nonces.consume(in.pop.nonce, ca.LabelEnroll, "", now) {
		writeErr(w, http.StatusForbidden, "bad_nonce")
		return
	}
	if err := ca.VerifyPoP(ca.LabelEnroll, in.pop.nonce, in.pop.spki, in.pop.sig); err != nil {
		writeErr(w, http.StatusForbidden, "bad_proof")
		return
	}
	id, err := newID("dv_")
	if err != nil {
		writeErr(w, http.StatusInternalServerError, "internal")
		return
	}
	h := sha256.Sum256(in.pop.spki)
	d, err := s.st.EnrollDevice(in.codeHash, now, store.Device{
		ID: id, Name: in.name, SPKI: in.pop.spki, SPKIHash: hex.EncodeToString(h[:]), EnrolledAt: now,
	})
	switch {
	case err == nil:
	case errors.Is(err, store.ErrConflict):
		writeErr(w, http.StatusConflict, "already_enrolled")
		return
	case errors.Is(err, store.ErrCodeInvalid), errors.Is(err, store.ErrFirmInactive):
		s.log.Warn("enroll_refused", "ip", ip)
		writeErr(w, http.StatusForbidden, "invalid_code")
		return
	default:
		s.log.Error("enroll_failed", "err", err.Error())
		writeErr(w, http.StatusInternalServerError, "internal")
		return
	}
	f, err := s.st.Firm(d.FirmID)
	if err != nil {
		writeErr(w, http.StatusInternalServerError, "internal")
		return
	}
	s.log.Info("device_enrolled", "device_id", d.ID, "firm_id", d.FirmID, "code_id", d.EnrollCodeID, "spki_sha256", d.SPKIHash, "ip", ip)
	writeJSON(w, http.StatusOK, enrollResponse{DeviceID: d.ID, FirmID: f.ID, FirmName: f.Name, FirmVerified: f.Verified})
}
