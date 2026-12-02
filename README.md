# Floating Translator

![Floating Translator for Windows showing the full translator, mini mode, and settings](assets/repository-banner.jpg)

[فارسی](README.fa.md) · [Windows releases](../../releases)

Floating Translator is a compact Windows desktop app for translating as you type, translating selected text in other apps, and captioning system audio. It uses C#, WPF, and .NET 10. The interface supports Persian (the default) and English, including Persian right-to-left layout and Vazirmatn when installed.

## Download and run

1. Download `FloatingTranslator-v1.0.0-win-x64.zip` from [Releases](../../releases).
2. Extract the archive and run `FloatingTranslator-v1.0.0-win-x64.exe` on Windows 11 x64. Keep the executable in a fixed location if you enable launch at sign-in. The executable includes the .NET runtime.
3. Click the floating button and open **Settings → Translation**. Add a profile, enter its provider details, mark it as the default, and save. You can keep multiple profiles for different providers or keys.
4. Type or paste text. Translation starts automatically after a short pause. The animated dots in the result show when work is pending.

The app uses your provider accounts and runs without a Floating Translator account or dedicated backend.

To verify a download, compare the result of `Get-FileHash .\FloatingTranslator-v1.0.0-win-x64.zip -Algorithm SHA256` with `SHA256SUMS.txt` from the same release.

## Everyday use

| Default shortcut | Action |
| --- | --- |
| `Ctrl+Alt+T` | Open or collapse the translator |
| `Ctrl+Alt+S` | Translate the selection in the active app |
| `Ctrl+Alt+C` | Translate clipboard text |
| `Ctrl+Alt+L` | Start or stop live system captions |
| `Ctrl+Enter` | Retry text translation in the full window |
| `Esc` | Collapse the translator |

- Drag the floating button to move it. Right-click it or inside the full window and choose **Mini mode**. Drag the divider to move the mini window or either side edge to resize it. The vertical swap button reverses the translation direction. The first click after the mini editor loses focus selects its existing text. Use the clear button to empty it. The right-click menu opens the full window or returns to the floating button.
- Source defaults to automatic detection and target to Persian. Language selections are remembered. Swap uses the available translation as the new input and the detected language as the reverse target when available. Change automatic detection, hotkeys, interface language, theme, font size, opacity, always-on-top, and launch at sign-in in **Settings → General & shortcuts**. Drag an edge or corner to resize the full window.
- Use the copy icon to copy the result. To replace selected text in another app, keep the original selection and use the result's context menu. This requires the other app to accept simulated copy and paste. The input supports up to 5,000 characters.
- Click the speaker to hear English, French, German, Spanish, or Italian using an installed Windows voice. Reading is local. Choose normal, slow, or slower in settings. Pressing the button again for the same text drops the speed one level when available. [Windows voice availability](https://support.microsoft.com/en-us/accessibility/windows/narrator/appendix-a-supported-languages-and-voices)
- Click **Microphone** for live transcription and translation as you speak. Recording stops after 10 seconds without speech. **Live captions** uses WASAPI loopback on the default playback device. Drag the caption window by its top bar. Restart captions after changing playback devices.
- The full window’s **×** hides the translator and floating button while the tray icon stays active. Double-click the tray icon to reopen. Right-click it and choose **Exit** to quit.

## Configure providers

Set up text translation and speech transcription in their respective settings tabs. For example, enter the Gemini key in **Translation** and the Groq key in **Speech & subtitles**.

### Text translation

| Provider | Base URL | Settings |
| --- | --- | --- |
| Google Translate | `https://translation.googleapis.com/language/translate/v2` | Enable Cloud Translation Basic v2 in Google Cloud and enter its API key. [Google Cloud](https://docs.cloud.google.com/translate/docs/reference/rest/v2/translate) |
| Azure Translator | `https://api.cognitive.microsofttranslator.com` | Enter the Translator resource key and its region if required. The optional model field is the Custom Translator category. [Microsoft Learn](https://learn.microsoft.com/en-us/rest/api/translator/translator/translate) |
| OpenAI-compatible LLM | Provider's API root, such as `https://api.groq.com/openai/v1` | Enter a provider key and exact supported chat model ID. The app appends `/chat/completions`. [Groq compatibility](https://console.groq.com/docs/openai) |
| Gemini | `https://generativelanguage.googleapis.com/v1beta/openai/` | Choose **OpenAI-compatible LLM**, use a Gemini API key and a supported model ID, and make the profile the default. [Gemini compatibility](https://ai.google.dev/gemini-api/docs/openai) |

### Speech and subtitles

| Provider | Base URL | Settings |
| --- | --- | --- |
| Groq Speech | `https://api.groq.com/openai/v1` | Enter a Groq API key. The default is `whisper-large-v3-turbo`. For Persian speech, try `whisper-large-v3` and explicitly select Persian as the source language. [Groq speech guide](https://console.groq.com/docs/speech-to-text) · [API keys](https://console.groq.com/keys) · [Rate limits](https://console.groq.com/docs/rate-limits) |
| Local Whisper | On this PC | Select Tiny (~33 MB) or Small (~191 MB), download the models, then save. Small requires more processing and can help with Persian. The bundled CPU runtime targets Windows 11 x64 with AVX2 and the x64 Visual C++ Redistributable. [Whisper.net](https://github.com/sandrohanea/whisper.net/tree/1.9.1) |
| Compatible Whisper server | For example `http://127.0.0.1:8000/v1` | Supply a running endpoint and its model ID. The app sends WAV data to `/audio/transcriptions`. |

Use HTTPS for remote providers. Compatible loopback servers can use a blank key if they accept unauthenticated requests. Saved keys remain masked, with one asterisk per character and copy/cut disabled. Paste to replace the entire key or select all and delete to remove it. Select **Save** to apply.

Local Whisper transcribes offline after downloading its models. Translating the transcript into a different language uses the configured translation provider. Silero can filter sections without speech when installed. Music overlapping a voice can still reduce accuracy. Live captions use bounded queues, so slow providers can cause older queued segments to be dropped. Error messages name the failed stage and provider. For HTTP 429 check the provider's quota. For HTTP 503 retry when the provider is available.

## Privacy and storage

Settings are stored in `%LOCALAPPDATA%\FloatingTranslator\settings.json` and local models in `%LOCALAPPDATA%\FloatingTranslator\models`. Windows DPAPI encrypts keys for the current Windows user. The app sends text to the selected translation provider and WAV segments to the selected cloud speech provider. Translation history and audio recordings are kept out of the app's disk storage. [Windows DPAPI](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata)

## Build and test

Run from the repository root in PowerShell on Windows x64 with the .NET 10 SDK.

```powershell
dotnet build FloatingTranslator.slnx -c Release
dotnet run --project src/FloatingTranslator/FloatingTranslator.csproj -- --open
dotnet run --project tests/FloatingTranslator.Tests/FloatingTranslator.Tests.csproj -c Release
dotnet run --project tests/FloatingTranslator.Tests/FloatingTranslator.Tests.csproj -c Release -- --desktop
dotnet publish src/FloatingTranslator/FloatingTranslator.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=embedded -o dist/windows-x64
.\tests\Smoke-Windows.ps1
```

The published file is `dist/windows-x64/FloatingTranslator.exe`. To test a renamed release executable, pass its path via `-Executable`. Exit the running translator before the smoke test. The tests use simulated HTTP responses, Windows DPAPI, and generated audio. Desktop tests require an interactive Windows session, a working default audio output, and an English Windows voice for the speech test.

| Path | Purpose |
| --- | --- |
| `src/FloatingTranslator/Views` and `ViewModels` | WPF UI and MVVM application state |
| `src/FloatingTranslator/Services` | Provider interfaces, HTTP, audio capture, speech detection |
| `src/FloatingTranslator/Platform` | Windows hotkeys, clipboard, speech playback, settings, DPAPI |
| `tests` | Behavior tests and packaged Windows smoke test |

To add a provider, implement `ITranslationProvider` or `ITranscriptionProvider` and register its ID and default settings. [Third-party notices](THIRD-PARTY-NOTICES.txt)
