using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace FloatingTranslator.Platform;

public enum Shortcut { Open = 1, Selection, Clipboard, Live }

public readonly record struct Hotkey(uint Modifiers, uint Key)
{
    public static Hotkey? Parse(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;
        var parts = input.Split('+', StringSplitOptions.TrimEntries);
        uint modifiers = 0;
        foreach (var part in parts[..^1])
        {
            uint bit = part.ToUpperInvariant() switch { "ALT" => 1, "CTRL" => 2, "SHIFT" => 4, "WIN" => 8, _ => 0 };
            if (bit == 0 || (modifiers & bit) != 0)
                throw Invalid();
            modifiers |= bit;
        }

        var name = parts[^1].ToUpperInvariant();
        if (name.Length == 1 && name[0] is >= '0' and <= '9')
            name = "D" + name;
        if (!Enum.TryParse<Key>(name, true, out var key) ||
            !(key is >= System.Windows.Input.Key.A and <= System.Windows.Input.Key.Z or
                >= System.Windows.Input.Key.D0 and <= System.Windows.Input.Key.D9 or
                >= System.Windows.Input.Key.F1 and <= System.Windows.Input.Key.F24) ||
            modifiers == 0 || char.IsDigit(name[0]) || name.Contains(','))
            throw Invalid();

        return new(modifiers, (uint)KeyInterop.VirtualKeyFromKey(key));
    }

    private static OperationError Invalid() =>
        new(UiText.Get("InvalidShortcut"));
}

public sealed class Hotkeys : IDisposable
{
    private readonly HwndSource _source;
    private readonly Dictionary<Shortcut, Hotkey> _registered = [];
    public event Action<Shortcut>? Pressed;

    public Hotkeys()
    {
        _source = new(new HwndSourceParameters("FloatingTranslator.Hotkeys") { ParentWindow = new nint(-3) });
        _source.AddHook(OnMessage);
    }

    public string? Configure(AppSettings settings, bool startup = false)
    {
        var pending = new Dictionary<Shortcut, Hotkey>();
        var hadError = false;
        foreach (var (shortcut, gesture) in new (Shortcut, string)[]
        {
            (Shortcut.Open, settings.OpenHotkey), (Shortcut.Selection, settings.SelectionHotkey),
            (Shortcut.Clipboard, settings.ClipboardHotkey), (Shortcut.Live, settings.LiveHotkey)
        })
        {
            try
            {
                if (Hotkey.Parse(gesture) is not { } parsed)
                    continue;
                if (pending.ContainsValue(parsed))
                    throw new OperationError(UiText.Get("DuplicateShortcuts"));
                pending[shortcut] = parsed;
            }
            catch (OperationError) when (startup) { hadError = true; }
        }

        if (pending.Count == _registered.Count && pending.All(pair => _registered.TryGetValue(pair.Key, out var old) && old == pair.Value))
            return hadError ? UiText.Get("HotkeyWarning") : null;

        var previous = _registered.ToArray();
        Clear();
        foreach (var (shortcut, key) in pending)
        {
            if (Register(shortcut, key))
                continue;
            if (startup)
            {
                hadError = true;
                continue;
            }
            Clear();
            foreach (var (oldShortcut, oldKey) in previous)
                Register(oldShortcut, oldKey);
            throw new OperationError(UiText.Get("HotkeyInUse"));
        }
        return hadError ? UiText.Get("HotkeyWarning") : null;
    }

    private bool Register(Shortcut shortcut, Hotkey key)
    {
        if (!RegisterHotKey(_source.Handle, (int)shortcut, key.Modifiers | 0x4000, key.Key))
            return false;
        _registered.Add(shortcut, key);
        return true;
    }

    private void Clear()
    {
        foreach (var shortcut in _registered.Keys)
            UnregisterHotKey(_source.Handle, (int)shortcut);
        _registered.Clear();
    }

    private nint OnMessage(nint handle, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && _registered.ContainsKey((Shortcut)(int)wParam))
        {
            handled = true;
            var shortcut = (Shortcut)(int)wParam;
            _source.Dispatcher.BeginInvoke(() => Pressed?.Invoke(shortcut));
        }
        return 0;
    }

    public void Dispose()
    {
        Clear();
        _source.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint window, int id);
}

public sealed record ExternalSelection(nint Window, nint Focus, string Text);

public sealed class DesktopClipboard
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly ushort[] Modifiers = [0x10, 0x11, 0x12, 0x5B, 0x5C];

    public Task<string> ReadAsync() => UseAsync(() => RetryAsync(() => Clipboard.GetText()));

    public Task CopyAsync(string text) => UseAsync(() => RetryAsync(() =>
    {
        Clipboard.SetText(text);
        return true;
    }));

    public Task<ExternalSelection> SelectionAsync() => UseAsync(async () =>
    {
        var window = GetForegroundWindow();
        var focus = FocusedControl(window);
        if (window == 0 || focus == 0)
            throw new OperationError(UiText.Get("SelectionWindowMissing"));
        await WaitForModifiersAsync();
        var text = await CaptureAsync(window, focus);
        return new ExternalSelection(window, focus, text);
    });

    public Task ReplaceAsync(ExternalSelection selection, string translation) => UseAsync(async () =>
    {
        if (GetForegroundWindow() != selection.Window)
        {
            if (!SetForegroundWindow(selection.Window))
                throw Changed();
            await Task.Delay(100);
        }
        await WaitForModifiersAsync();
        var current = await CaptureAsync(selection.Window, selection.Focus);
        if (!string.Equals(current, selection.Text, StringComparison.Ordinal))
            throw Changed();

        var snapshot = await SnapshotAsync();
        uint ownedSequence = 0;
        try
        {
            EnsureTarget(selection.Window, selection.Focus);
            await RetryAsync(() =>
            {
                EnsureTarget(selection.Window, selection.Focus);
                if (GetClipboardSequenceNumber() != snapshot.Sequence)
                    throw Changed();
                Clipboard.SetText(translation);
                ownedSequence = GetClipboardSequenceNumber();
                return true;
            });
            EnsureTarget(selection.Window, selection.Focus);
            if (GetClipboardSequenceNumber() != ownedSequence)
                throw Changed();
            SendControlKey(0x56);
            await Task.Delay(450);
        }
        finally { await RestoreAsync(snapshot.Data, ownedSequence); }
        return true;
    });

    private static async Task<string> CaptureAsync(nint window, nint focus)
    {
        var snapshot = await SnapshotAsync();
        uint ownedSequence = 0;
        try
        {
            EnsureTarget(window, focus);
            SendControlKey(0x43);
            for (var attempt = 0; attempt < 30; attempt++)
            {
                await Task.Delay(25);
                EnsureTarget(window, focus);
                var sequence = GetClipboardSequenceNumber();
                if (sequence == snapshot.Sequence)
                    continue;
                var owner = GetClipboardOwner();
                if (owner == 0 || ProcessId(owner) != ProcessId(window))
                    throw new OperationError(UiText.Get("ClipboardUnverified"));
                ownedSequence = sequence;
                var text = await RetryAsync(() => Clipboard.GetText());
                EnsureTarget(window, focus);
                if (GetClipboardSequenceNumber() != ownedSequence)
                    throw Changed();
                if (string.IsNullOrWhiteSpace(text))
                    break;
                return text;
            }
            throw new OperationError(UiText.Get("SelectionNotCopied"));
        }
        finally { await RestoreAsync(snapshot.Data, ownedSequence); }
    }

    private async Task<T> UseAsync<T>(Func<Task<T>> work)
    {
        await _gate.WaitAsync();
        try { return await work(); }
        finally { _gate.Release(); }
    }

    public static Task<(IDataObject? Data, uint Sequence)> SnapshotAsync() => RetryAsync(() =>
    {
        var sequence = GetClipboardSequenceNumber();
        var current = Clipboard.GetDataObject();
        var saved = new DataObject();
        var savedAny = false;
        if (current is not null)
        {
            // OLE clipboard objects can depend on the current system clipboard. Materialize
            // supported formats before Ctrl+C replaces their backing data.
            foreach (var format in current.GetFormats(autoConvert: false))
            {
                var value = current.GetData(format, autoConvert: false);
                object? copy = value switch
                {
                    string => value,
                    string[] paths => paths.Clone(),
                    byte[] bytes => new MemoryStream((byte[])bytes.Clone()),
                    MemoryStream stream => new MemoryStream(stream.ToArray()),
                    BitmapSource image => BitmapFrame.Create(image),
                    _ => null
                };
                if (copy is null)
                    continue;
                saved.SetData(format, copy, autoConvert: false);
                savedAny = true;
            }
        }
        if (sequence != GetClipboardSequenceNumber())
            throw new ExternalException();
        return ((IDataObject?)(savedAny ? saved : null), sequence);
    });

    private static async Task RestoreAsync(IDataObject? data, uint sequence)
    {
        if (sequence == 0)
            return;
        await RetryAsync(() =>
        {
            if (sequence != GetClipboardSequenceNumber())
                return false;
            if (data is null)
                Clipboard.Clear();
            else
                Clipboard.SetDataObject(data, true);
            return true;
        });
    }

    private static async Task<T> RetryAsync<T>(Func<T> work)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return work(); }
            catch (ExternalException)
            {
                if (attempt == 7)
                    throw new OperationError(UiText.Get("ClipboardUnavailable"));
                await Task.Delay(35);
            }
        }
    }

    private static async Task WaitForModifiersAsync()
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            if (!Modifiers.Any(key => GetAsyncKeyState(key) < 0))
                return;
            await Task.Delay(25);
        }
        throw new OperationError(UiText.Get("ReleaseHotkey"));
    }

    private static void EnsureTarget(nint window, nint focus)
    {
        if (GetForegroundWindow() != window || FocusedControl(window) != focus)
            throw Changed();
    }

    private static OperationError Changed() =>
        new(UiText.Get("SelectionChanged"));

    private static nint FocusedControl(nint window)
    {
        var thread = GetWindowThreadProcessId(window, out _);
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        return thread != 0 && GetGUIThreadInfo(thread, ref info) ? info.Focus : 0;
    }

    private static uint ProcessId(nint window)
    {
        GetWindowThreadProcessId(window, out var id);
        return id;
    }

    private static void SendControlKey(ushort key)
    {
        var input = new[] { Input.Keyboard(0x11, 0), Input.Keyboard(key, 0), Input.Keyboard(key, 2), Input.Keyboard(0x11, 2) };
        if (SendInput((uint)input.Length, input, Marshal.SizeOf<Input>()) != input.Length)
            throw new OperationError(UiText.Get("CannotSendKeys"));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputData Data;
        public static Input Keyboard(ushort key, uint flags) =>
            new() { Type = 1, Data = new() { Keyboard = new() { Key = key, Flags = flags } } };
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput { public ushort Key, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }

    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern nint GetClipboardOwner();
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo information);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] input, int size);
}
