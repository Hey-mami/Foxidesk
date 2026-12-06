# Handoff: S6-1 (MSI / WiX) + S6-2 (Group Policy) — branch `faz/ci-s6-msi`

## Done
- **S6-2 (green in CI):**
  - Core `app/FoxiDesk.Core/Policy/HostPolicy.cs`: `IPolicySource`, `PolicyNames`, `HostPolicy`, `MemoryPolicySource`.
  - Host-side enforcement: `HostAgent.Policy` is re-read on every incoming connection. It handles DisableIncoming (reject
    without a prompt, audit `reject/policy`), MaxViewers (a ceiling), and unattended/chat/annotation/tools (withheld). File
    permissions are clamped, and `SetFileRead(true)` is refused. Restart is refused without a prompt.
  - Contract additions: `ConsentRequest.OfferFileTransfer` (default true) and the AgentWire `NoFileTransfer` field.
  - Windows `app/FoxiDesk.Windows/Policy/RegistryPolicySource.cs` reads HKLM\Software\Policies\<Brand> (64-bit view).
    `HostPolicyReader.Current()` is the shortcut.
  - Wiring:
    - The service sets `agent.Policy` and does not announce on the LAN when incoming connections are disabled.
    - AppHost sets `agent.Policy`, uses `EffectiveMaxViewers` and polls the policy every 5 s. It adds the
      `HostState.Managed` state ("Gelen bağlantılar kapalı").
    - Settings: a "Kurum ilkeleri" card and a locked MaxViewers with the note "Bu ayar kurumunuz tarafından yönetiliyor."
    - Unattended summary and admin window are locked.
    - The consent window hides "Dosya gönderebilir" when policy forbids it.
  - Policy files: `deploy/gpo/FoxiDesk.admx` + `tr-TR`/`en-US` ADML.
  - Tests:
    - `FoxiDesk.Tests/PolicyTests.cs` covers precedence and end-to-end enforcement, and checks that ADMX value names and
      strings stay in sync.
    - `FoxiDesk.Windows.Tests/RegistryPolicyTests.cs`.
    - `FoxiDesk.Desktop.Tests/ManagedSettingsTests.cs`.
  - Screenshots: `43b-main-settings-security-managed`, `16-main-host-managed` and `64b-consent-policy-nofiles`. The layout
    report is clean for all 6 theme/accent combinations.
- **S6-1:**
  - `deploy/msi/FoxiDesk.Msi.wixproj` (WiX **5.0.2**, Firewall + Util extensions, `packages.lock.json`, not in the sln)
    and `deploy/msi/Package.wxs`.
  - CI job `msi (WiX)`: publish → build → silent install / verify / same-version upgrade / uninstall smoke →
    artifact `FoxiDesk-msi-x64`.
  - Dependabot ignores WiX major upgrades.
- Docs: `docs/adr/008-wix-msi.md` (license finding), an ADR-006 addendum, `docs/kurumsal-dagitim.md`, `core-api.md`,
  CHANGELOG, NEXT and BACKLOG.

## WiX license finding
- 4.x/5.x are MS-RL with no fee. 6.x/7.x ship with the "Open Source Maintenance Fee" EULA (`OSMFEULA.txt` on NuGet): users
  who earn revenue must pay a fee to use the binaries. v7 also requires `wix eula accept`.
- We pinned 5.0.2. Its security support ended on 2026-02-05, so the product owner needs to decide later (ADR-008).

## Left / in progress
- The `msi (WiX)` job was still being fixed for ICE validation errors:
  - WIX1149 (`ServiceConfigFailureActions`) was fixed by switching to `util:ServiceConfig`.
  - ICE43/ICE57 come from the Start-menu shortcut in a per-machine install. They are now suppressed with a justification
    in the wixproj; this is the last push.
  - ICE61 comes from AllowSameVersionUpgrades and is also suppressed.
- If the build passes, check the smoke step:
  - 8 firewall rules, none of them on the Public profile.
  - Service is Auto and runs as LocalSystem.
  - Unattended access is not enabled.
  - After uninstall, the service, rules, files and shortcut are gone.
  - Likely tweaks: the `Profile` string on `Get-NetFirewallRule` and the format of `LocalPort`.
- Not done: the brand name is hardcoded in the ADMX/ADML (ADMX cannot read `brand.json`; this is noted in the files).
  Third-party notice for the MS-RL CA DLLs (Faz 8). Code signing comes later, once the certificate exists.

## How to verify
```bash
dotnet build FoxiDesk.sln && dotnet test app/FoxiDesk.Tests --filter "FullyQualifiedName~PolicyTests"
gh run list --branch faz/ci-s6-msi   # all jobs green, including "msi (WiX)"
```
On a Windows VM, follow `docs/kurumsal-dagitim.md`:
1. Run `msiexec /i FoxiDesk-0.2.0-x64.msi /qn`.
2. Set `HKLM\Software\Policies\FoxiDesk\MaxViewers=1` (DWORD), then check Settings › Güvenlik: the setting is locked.
3. Set `DisableIncoming=1`, then confirm the home screen says "Gelen bağlantılar kapalı" and an incoming connection is
   rejected.
