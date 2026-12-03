using System.IO;
using FoxiDesk.Core.Config;
using FoxiDesk.Core.Service;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Desktop.Views;

namespace FoxiDesk.Desktop.Tests;

/// <summary>S3-6: ilk kurulum sihirbazının bağlantı kodu adımı (2c–2e), Ayarlar › Bağlantı (8a), --code ve servis komutu.</summary>
public class ConnectionCodeViewModelTests
{
    private const string Pin = "32f7ff1c9a0b4e5d8c7b6a5f4e3d2c1b0a9f8e7d6c5b4a39281706f5e4d3b051";
    private const string Code = "FOXI1:192.168.1.10:8443:" + Pin;

    private static FirstRunViewModel AtServerStep(Func<string?>? clipboard = null)
    {
        var vm = new FirstRunViewModel { ClipboardReader = clipboard, Mode = ConnectionMode.Relay };
        vm.NextCommand.Execute(null);
        Assert.Equal(FirstRunStep.Server, vm.Step);
        return vm;
    }

    [WindowsFact]
    public void Continue_is_disabled_with_reason_until_code_is_valid()
    {
        var vm = AtServerStep();
        Assert.False(vm.CanContinue);
        Assert.False(vm.NextCommand.CanExecute(null));
        Assert.Equal("Devam etmek için bağlantı kodunu yapıştırın.", vm.ContinueHint);
        Assert.Null(vm.CodeError);

        // Yazmaya yeni başlandı: henüz hata yok.
        vm.ConnectionCodeText = "FOX";
        Assert.Null(vm.CodeError);

        vm.ConnectionCodeText = "  " + Code.Replace(Pin, Pin.ToUpperInvariant(), StringComparison.Ordinal) + "\r\n";
        Assert.True(vm.CodeValid);
        Assert.True(vm.NextCommand.CanExecute(null));
        Assert.Null(vm.ContinueHint);
        Assert.Equal("192.168.1.10", vm.SummaryHost);
        Assert.Equal("8443", vm.SummaryPort);
        Assert.StartsWith("32f7 ff1c", vm.SummaryId, StringComparison.Ordinal);

        vm.NextCommand.Execute(null);
        Assert.Equal(FirstRunStep.Name, vm.Step);
        var s = new AppSettings();
        vm.ApplyTo(s);
        Assert.Equal(ConnectionMode.Relay, s.Mode);
        Assert.Equal("192.168.1.10", s.RelayHost);
        Assert.Equal(8443, s.RelayPort);
        Assert.Equal(Pin, s.RelayPin);
        Assert.True(s.IsRelayConfigured);
    }

    [WindowsTheory]
    [InlineData("merhaba", "Bu bir bağlantı kodu değil. Kod FOXI1: ile başlar ve tek satırdır.")]
    [InlineData("FOXI1:10.0.0.5:99999:" + Pin, "Port 1–65535 arasında olmalı.")]
    [InlineData("FOXI1:10.0.0.5:8443:32f7ff1c", "Sunucu kimliği 64 karakter olmalı (şu an 8).")]
    [InlineData("FOXI2:10.0.0.5:8443:" + Pin, "Bu kod daha yeni bir sürüm için (FOXI2). Uygulamayı güncelleyin.")]
    [InlineData("Relay SPKI SHA-256 pin: " + Pin, ConnectionCode.PinLineMessage)]
    public void Invalid_code_shows_inline_error_and_blocks_continue(string text, string error)
    {
        var vm = AtServerStep();
        vm.ConnectionCodeText = text;
        Assert.Equal(error, vm.CodeError);
        Assert.False(vm.CodeValid);
        Assert.False(vm.NextCommand.CanExecute(null));
        Assert.Null(vm.ContinueHint); // hata metni zaten görünüyor
        vm.NextCommand.Execute(null);
        Assert.Equal(FirstRunStep.Server, vm.Step);
    }

    [WindowsFact]
    public void Clipboard_code_is_only_offered_never_applied()
    {
        var vm = new FirstRunViewModel { ClipboardReader = () => Code };
        vm.CheckClipboard();
        // 2a: kullanıcı henüz seçim yapmadı → "Firma sunucusu ile" önceden seçili.
        Assert.Equal(ConnectionMode.Relay, vm.Mode);
        vm.NextCommand.Execute(null);
        Assert.Equal(FirstRunStep.Server, vm.Step);
        vm.CheckClipboard();
        Assert.True(vm.ShowClipboardOffer);
        Assert.Equal("", vm.ConnectionCodeText); // kendiliğinden yazılmadı
        Assert.False(vm.CodeValid);

        vm.UseClipboardCommand.Execute(null);
        Assert.Equal(Code, vm.ConnectionCodeText);
        Assert.True(vm.CodeValid);
        Assert.False(vm.ShowClipboardOffer);
    }

    [WindowsFact]
    public void Clipboard_does_not_override_users_mode_choice_and_ignores_garbage()
    {
        var vm = new FirstRunViewModel { ClipboardReader = () => Code, Mode = ConnectionMode.Lan };
        vm.CheckClipboard();
        Assert.Equal(ConnectionMode.Lan, vm.Mode);

        var garbage = new FirstRunViewModel { ClipboardReader = () => "Relay SPKI SHA-256 pin: " + Pin };
        garbage.CheckClipboard();
        Assert.Null(garbage.ClipboardCode);
        Assert.Equal(ConnectionMode.Lan, garbage.Mode);

        var throwing = new FirstRunViewModel { ClipboardReader = () => throw new InvalidOperationException("pano kilitli") };
        throwing.CheckClipboard();
        Assert.Null(throwing.ClipboardCode);
    }

    [WindowsFact]
    public void Manual_entry_still_works()
    {
        var vm = AtServerStep();
        vm.ManualEntryCommand.Execute(null);
        Assert.True(vm.NextCommand.CanExecute(null));
        vm.RelayHost = "relay.firma.com.tr";
        vm.RelayPin = "32f7";
        vm.NextCommand.Execute(null);
        Assert.Equal(FirstRunStep.Server, vm.Step);
        Assert.NotNull(vm.RelayPinError);
        vm.RelayPin = Pin.ToUpperInvariant();
        vm.NextCommand.Execute(null);
        Assert.Equal(FirstRunStep.Name, vm.Step);
        var s = new AppSettings();
        vm.ApplyTo(s);
        Assert.Equal("relay.firma.com.tr", s.RelayHost);
        Assert.Equal(Pin, s.RelayPin);
    }

    private static AppSettings RelaySource() => new()
    {
        ConnectionMode = ConnectionMode.Relay,
        RelayHost = "10.0.0.5",
        RelayPort = 8443,
        RelayPin = new string('a', 64),
    };

    [WindowsFact]
    public void Settings_new_code_fills_fields_and_saves()
    {
        var src = RelaySource();
        var vm = new SettingsViewModel(src, null);
        Assert.False(vm.ShowAdvanced); // sunucu ayarlı: elle düzenleme kapalı başlar
        vm.NewCodeText = "FOXI1:[2001:db8::1]:443:" + Pin;
        Assert.True(vm.NewCodeValid);
        Assert.Contains("2001:db8::1", vm.NewCodeSummary, StringComparison.Ordinal);
        Assert.Equal("2001:db8::1", vm.RelayHost);
        Assert.Equal("443", vm.RelayPort);
        Assert.True(vm.IsDirty);
        Assert.True(vm.TryApply(src));
        Assert.Equal("2001:db8::1", src.RelayHost);
        Assert.Equal(443, src.RelayPort);
        Assert.Equal(Pin, src.RelayPin);
    }

    [WindowsFact]
    public void Settings_invalid_new_code_blocks_save_and_revert_clears_it()
    {
        var src = RelaySource();
        var vm = new SettingsViewModel(src, null);
        vm.NewCodeText = "FOXI1:10.0.0.6:8443:abc";
        Assert.Equal("Sunucu kimliği 64 karakter olmalı (şu an 3).", vm.NewCodeError);
        Assert.True(vm.IsDirty);
        Assert.True(vm.ConnectionHasError);
        Assert.False(vm.TryApply(src));
        Assert.Equal(SettingsSection.Connection, vm.Section);
        Assert.Equal("10.0.0.5", src.RelayHost);
        vm.Revert();
        Assert.Equal("", vm.NewCodeText);
        Assert.Null(vm.NewCodeError);
        Assert.False(vm.IsDirty);
    }

    [WindowsFact]
    public void Command_line_code_sets_relay()
    {
        var s = new AppSettings();
        Assert.Null(s.ApplyCommandLine(["--code", Code, "--name", "Ayşe"]));
        Assert.Equal(ConnectionMode.Relay, s.Mode);
        Assert.Equal("192.168.1.10", s.RelayHost);
        Assert.Equal(8443, s.RelayPort);
        Assert.Equal(Pin, s.RelayPin);

        var bad = new AppSettings();
        Assert.Equal("--code: Port 1–65535 arasında olmalı.", bad.ApplyCommandLine(["--code", "FOXI1:10.0.0.5:0:" + Pin]));
        Assert.Equal("--code için değer eksik.", new AppSettings().ApplyCommandLine(["--code"]));
    }

    [WindowsFact]
    public void Service_set_relay_code_writes_config_and_keeps_unattended()
    {
        var dir = Directory.CreateTempSubdirectory("foxicode").FullName;
        try
        {
            var store = new ServiceConfigStore(Path.Combine(dir, "service.json"));
            store.Update(c => c.Unattended.Enabled = true);

            var (bad, msg) = ServiceCommands.ApplyRelayCode(store, "FOXI2:x");
            Assert.Equal(2, bad);
            Assert.Contains("FOXI2", msg, StringComparison.Ordinal);
            Assert.True(store.Read().IsLanMode);

            var (ok, _) = ServiceCommands.ApplyRelayCode(store, Code);
            Assert.Equal(0, ok);
            var c = store.Read();
            Assert.False(c.IsLanMode);
            Assert.Equal("192.168.1.10", c.RelayHost);
            Assert.Equal(8443, c.RelayPort);
            Assert.Equal(Pin, c.RelayPin);
            Assert.True(c.Unattended.Enabled);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
