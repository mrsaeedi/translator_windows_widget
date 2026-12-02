using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Win32;

namespace FloatingTranslator.Platform;

public sealed class SettingsStore(string? directory = null)
{
    private readonly string _directory = directory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FloatingTranslator");
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    public AppSettings Load()
    {
        var path = Path.Combine(_directory, "settings.json");
        if (!File.Exists(path))
            return new();

        var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions)
            ?? throw new JsonException();
        settings.Providers ??= [];
        foreach (var (id, defaults) in AppSettings.DefaultProviders())
        {
            if (!settings.Providers.TryGetValue(id, out var profile) || profile is null)
                settings.Providers[id] = defaults;
        }

        settings.TextProvider = settings.TextProvider is "google" or "azure" or "compatible" ? settings.TextProvider : "google";
        settings.TranslationProfiles ??= [];
        settings.TranslationProfiles.RemoveAll(profile => profile?.Options is null ||
            profile.Kind is not ("google" or "azure" or "compatible"));
        settings.DefaultTranslationProfile = Math.Clamp(settings.DefaultTranslationProfile, 0,
            Math.Max(0, settings.TranslationProfiles.Count - 1));
        settings.SpeechProvider = settings.SpeechProvider is "local" or "whisper" or "groq" ? settings.SpeechProvider : "groq";
        settings.Source = Languages.Source(settings.Source).Code;
        if (settings.LastSource is not null)
            settings.LastSource = Languages.Source(settings.LastSource).Code;
        var manualSource = Languages.Source(settings.ManualSource);
        settings.ManualSource = manualSource == Languages.Detect ? "en" : manualSource.Code;
        settings.Target = Languages.Target(settings.Target).Code;
        settings.UiLanguage = settings.UiLanguage == "en" ? "en" : "fa";
        settings.FontSize = Math.Clamp(settings.FontSize, 13, 26);
        settings.Opacity = Math.Clamp(settings.Opacity, .65, 1);
        if (!Enum.IsDefined(settings.SpeechSpeed))
            settings.SpeechSpeed = PlaybackSpeed.Normal;
        return settings;
    }

    public static AppSettings Copy(AppSettings source) =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(source, JsonOptions), JsonOptions)!;

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "settings.json");
        var temp = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, settings, JsonOptions);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}

public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "FloatingTranslator";

    public static string? Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(Name) as string;
    }

    public static void Write(string? value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (value is null)
            key.DeleteValue(Name, throwOnMissingValue: false);
        else
            key.SetValue(Name, value);
    }

    public static string Command => $"\"{Environment.ProcessPath}\" --startup";
}

public static class Dpapi
{
    public static string Protect(string secret)
    {
        var bytes = Encoding.UTF8.GetBytes(secret);
        try { return Convert.ToBase64String(Transform(bytes, protect: true)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public static string Unprotect(string? secret)
    {
        if (string.IsNullOrEmpty(secret))
            return "";
        var bytes = Transform(Convert.FromBase64String(secret), protect: false);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static byte[] Transform(byte[] data, bool protect)
    {
        var input = new Blob { Size = data.Length, Data = Marshal.AllocHGlobal(data.Length) };
        Blob output = default;
        try
        {
            Marshal.Copy(data, 0, input.Data, input.Size);
            const int noUi = 1;
            var ok = protect
                ? CryptProtectData(ref input, 0, 0, 0, 0, noUi, out output)
                : CryptUnprotectData(ref input, 0, 0, 0, 0, noUi, out output);
            if (!ok)
                throw new CryptographicException(Marshal.GetLastPInvokeError());

            var bytes = new byte[output.Size];
            Marshal.Copy(output.Data, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            for (var index = 0; index < input.Size; index++)
                Marshal.WriteByte(input.Data, index, 0);
            Marshal.FreeHGlobal(input.Data);
            if (output.Data != 0)
            {
                for (var index = 0; index < output.Size; index++)
                    Marshal.WriteByte(output.Data, index, 0);
                LocalFree(output.Data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Size; public nint Data; }

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob input, nint description, nint entropy, nint reserved, nint prompt, int flags, out Blob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob input, nint description, nint entropy, nint reserved, nint prompt, int flags, out Blob output);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}
