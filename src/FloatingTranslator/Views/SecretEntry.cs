using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FloatingTranslator.Platform;

namespace FloatingTranslator.Views;

internal sealed class SecretEntry
{
    private readonly PasswordBox _box;
    private bool _edited;

    public SecretEntry(PasswordBox box)
    {
        _box = box;
        _box.PasswordChanged += (_, _) => _edited = true;
        _box.GotKeyboardFocus += (_, _) => _box.SelectAll();
        CommandManager.AddPreviewCanExecuteHandler(_box, BlockClipboardExport);
        DataObject.AddPastingHandler(_box, (_, _) => _box.SelectAll());
    }

    public void Load(ProviderOptions options)
    {
        try { _box.Password = Dpapi.Unprotect(options.EncryptedKey); }
        catch (Exception exception) when (exception is CryptographicException or FormatException) { _box.Clear(); }
        _edited = false;
    }

    public void Save(ProviderOptions options)
    {
        if (!_edited)
            return;
        var replacement = _box.Password.Trim();
        options.EncryptedKey = replacement.Length == 0 ? "" : Dpapi.Protect(replacement);
        _edited = false;
    }

    private static void BlockClipboardExport(object sender, CanExecuteRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Copy && e.Command != ApplicationCommands.Cut)
            return;
        e.CanExecute = false;
        e.Handled = true;
    }
}
