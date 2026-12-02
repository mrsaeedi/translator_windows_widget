using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;

namespace FloatingTranslator;

public sealed class UiText : INotifyPropertyChanged
{
    private static readonly Dictionary<string, (string Persian, string English)> Strings = new(StringComparer.Ordinal)
    {
        ["Title"] = ("مترجم", "Translator"),
        ["SettingsTitle"] = ("تنظیمات مترجم شناور", "Translator settings"),
        ["Settings"] = ("تنظیمات", "Settings"),
        ["CloseSettings"] = ("بستن تنظیمات", "Close settings"),
        ["Translation"] = ("ترجمه", "Translation"),
        ["SpeechTab"] = ("گفتار و زیرنویس", "Speech & subtitles"),
        ["General"] = ("عمومی و میانبرها", "General & shortcuts"),
        ["TranslationServices"] = ("سرویس‌های ترجمه", "Translation services"),
        ["AddProfile"] = ("＋ افزودن جدید", "＋ Add new"),
        ["SpeechService"] = ("سرویس تبدیل صدا به متن", "Speech-to-text service"),
        ["BaseUrl"] = ("نشانی پایه (Base URL)", "Base URL"),
        ["Endpoint"] = ("نشانی پایه", "Base URL"),
        ["ModelName"] = ("نام مدل", "Model name"),
        ["Model"] = ("مدل", "Model"),
        ["LocalModel"] = ("مدل گفتار محلی", "Local speech model"),
        ["Tiny"] = ("Tiny · سبک و سریع", "Tiny · lightweight and fast"),
        ["Small"] = ("Small · دقیق‌تر برای فارسی", "Small · more accurate for Persian"),
        ["DownloadTiny"] = ("دریافت مدل‌ها · حدود ۳۳ مگابایت", "Download models · about 33 MB"),
        ["GroqKeys"] = ("ساخت کلید API در Groq", "Create a Groq API key"),
        ["GroqAccuracy"] = ("برای دقت بیشتر گفتار فارسی، مدل whisper-large-v3 را وارد کنید.", "For more accurate Persian transcription, enter whisper-large-v3 as the model."),
        ["SpeechDescription"] = ("سرویس تبدیل صدا به متنِ میکروفون و زیرنویس زنده.", "Speech-to-text service for the microphone and live subtitles."),
        ["AutoSource"] = ("تشخیص خودکار زبان مبدأ", "Detect source language automatically"),
        ["DefaultSource"] = ("مبدأ دستی پیش‌فرض", "Default manual source"),
        ["DefaultTarget"] = ("مقصد پیش‌فرض", "Default target"),
        ["DarkTheme"] = ("تم تاریک", "Dark theme"),
        ["KeepOnTop"] = ("پنجرهٔ مترجم همیشه روی سایر پنجره‌ها باشد", "Keep the translator above other windows"),
        ["AutoStart"] = ("اجرای خودکار هنگام ورود به ویندوز", "Start automatically when signing in to Windows"),
        ["SpeechSpeed"] = ("سرعت خواندن متن", "Text playback speed"),
        ["Normal"] = ("عادی", "Normal"),
        ["Slow"] = ("آهسته", "Slow"),
        ["Slower"] = ("آهسته‌تر", "Slower"),
        ["TextSize"] = ("اندازهٔ متن", "Text size"),
        ["Opacity"] = ("شفافیت پنجره", "Window opacity"),
        ["Hotkeys"] = ("میانبرهای سراسری", "Global shortcuts"),
        ["ToggleTranslator"] = ("باز یا جمع کردن مترجم", "Open or collapse the translator"),
        ["TranslateSelection"] = ("ترجمهٔ متن انتخاب‌شده", "Translate selected text"),
        ["TranslateClipboard"] = ("ترجمهٔ کلیپ‌بورد", "Translate clipboard"),
        ["ToggleSubtitles"] = ("شروع یا توقف زیرنویس", "Start or stop subtitles"),
        ["DisableShortcut"] = ("برای غیرفعال کردن میانبر، کادر آن را خالی بگذارید.", "Leave a shortcut field blank to disable it."),
        ["Save"] = ("ذخیره", "Save"),
        ["Cancel"] = ("انصراف", "Cancel"),
        ["DialogLanguage"] = ("زبان رابط برنامه", "Interface language"),
        ["RemoveProfile"] = ("حذف کارت", "Remove card"),
        ["DefaultService"] = ("سرویس پیش‌فرض", "Default service"),
        ["TranslationService"] = ("سرویس ترجمه", "Translation service"),
        ["Compatible"] = ("LLM سازگار با OpenAI", "OpenAI-compatible LLM"),
        ["Region"] = ("منطقه (Azure Region)", "Azure region"),
        ["AzureRegion"] = ("منطقه آژور", "Azure region"),
        ["ApiKey"] = ("کلید API", "API key"),
        ["TranslationKey"] = ("کلید API ترجمه", "Translation API key"),
        ["CategoryOptional"] = ("Category (اختیاری)", "Category (optional)"),
        ["ModelOptional"] = ("مدل (اختیاری)", "Model (optional)"),
        ["OpenTranslator"] = ("باز کردن مترجم", "Open translator"),
        ["OpenBubble"] = ("باز کردن مترجم شناور", "Open the floating translator"),
        ["DragBubble"] = ("مترجم شناور · برای جابه‌جایی بکشید", "Floating translator · drag to move"),
        ["MiniMode"] = ("حالت مینی", "Mini mode"),
        ["ExitMini"] = ("خروج از حالت مینی", "Exit mini mode"),
        ["OpenFull"] = ("باز کردن پنجرهٔ کامل", "Open full window"),
        ["CloseApplication"] = ("بستن برنامه", "Close application"),
        ["Exit"] = ("خروج", "Exit"),
        ["Collapse"] = ("جمع کردن به دکمهٔ شناور", "Collapse to the floating button"),
        ["HideWindow"] = ("پنهان کردن پنجره", "Hide window"),
        ["SourceLanguage"] = ("زبان مبدأ", "Source language"),
        ["TargetLanguage"] = ("زبان مقصد", "Target language"),
        ["ClearInput"] = ("پاک کردن متن مبدأ", "Clear source text"),
        ["SpeakSource"] = ("خواندن متن مبدأ", "Read source text aloud"),
        ["SpeakOutput"] = ("خواندن ترجمه", "Read translation aloud"),
        ["SwapWithText"] = ("تغییر جهت و انتقال ترجمه به کادر مبدأ", "Swap languages and move the translation to the source box"),
        ["SwapLanguages"] = ("جابه‌جایی زبان‌ها", "Swap languages"),
        ["ResizeMini"] = ("برای تغییر عرض بکشید", "Drag to resize width"),
        ["SourceText"] = ("متن مبدأ", "Source text"),
        ["TranslatedText"] = ("متن ترجمه‌شده", "Translated text"),
        ["CopyTranslation"] = ("کپی ترجمه", "Copy translation"),
        ["Cut"] = ("برش", "Cut"),
        ["Copy"] = ("کپی", "Copy"),
        ["Paste"] = ("چسباندن", "Paste"),
        ["CopySelection"] = ("کپی بخش انتخاب‌شده", "Copy selected text"),
        ["SelectAll"] = ("انتخاب همه", "Select all"),
        ["ReplaceSelection"] = ("جایگزینی انتخاب در برنامهٔ مبدأ", "Replace selection in the source application"),
        ["CancelRequest"] = ("لغو درخواست", "Cancel request"),
        ["Translating"] = ("در حال ترجمه", "Translating"),
        ["LiveSubtitles"] = ("زیرنویس زنده", "Live subtitles"),
        ["LiveSubtitlesIndicator"] = ("●  زیرنویس زنده", "●  Live subtitles"),
        ["StopSubtitles"] = ("توقف زیرنویس", "Stop subtitles"),
        ["Microphone"] = ("میکروفون", "Microphone"),
        ["StopRecording"] = ("پایان ضبط", "Stop recording"),
        ["Recording"] = ("در حال ضبط میکروفون…", "Recording microphone…"),
        ["Copied"] = ("ترجمه کپی شد.", "Translation copied."),
        ["Canceled"] = ("درخواست لغو شد.", "Request canceled."),
        ["WaitingAudio"] = ("در انتظار گفتار از صدای سیستم…", "Waiting for speech from system audio…"),
        ["Replaced"] = ("ترجمه به برنامهٔ مبدأ فرستاده شد.", "Translation sent to the source application."),
        ["GenericError"] = ("عملیات انجام نشد. دوباره امتحان کنید.", "The operation failed. Try again."),
        ["SettingsLoadError"] = ("تنظیمات ذخیره‌شده خوانده نشد. تنظیمات پیش‌فرض بارگیری شد.", "Saved settings could not be read. Default settings were loaded."),
        ["SettingsSaveError"] = ("تنظیمات ذخیره نشد. دسترسی فایل و رجیستری را بررسی کنید.", "Could not save settings. Check file and registry permissions."),
        ["CheckAutoStart"] = (" وضعیت اجرای خودکار را در تنظیمات ویندوز بررسی کنید.", " Check the startup entry in Windows settings."),
        ["LanguageSaveError"] = ("انتخاب زبان در تنظیمات ذخیره نشد.", "Could not save the selected languages."),
        ["InvalidShortcut"] = ("قالب میانبر معتبر نیست. نمونهٔ معتبر Ctrl+Alt+T یا Ctrl+F8 است.", "Invalid shortcut. Use a format such as Ctrl+Alt+T or Ctrl+F8."),
        ["DuplicateShortcuts"] = ("میانبرهای سراسری باید متفاوت باشند.", "Global shortcuts must be unique."),
        ["HotkeyWarning"] = ("یک یا چند میانبر ثبت نشد. تنظیمات را بررسی کنید.", "Could not register one or more shortcuts. Check your settings."),
        ["HotkeyInUse"] = ("یکی از میانبرها رزرو شده یا برنامهٔ دیگری از آن استفاده می‌کند.", "A shortcut is reserved or is already used by another application."),
        ["SelectionWindowMissing"] = ("پنجرهٔ متن انتخاب‌شده پیدا نشد.", "Could not find the window containing the selected text."),
        ["ClipboardUnverified"] = ("تغییر کلیپ‌بورد از برنامهٔ مبدأ قابل تأیید نبود.", "Could not verify a clipboard update from the source application."),
        ["SelectionNotCopied"] = ("متن انتخاب‌شده کپی نشد. ابتدا متن را در برنامهٔ مبدأ انتخاب کنید.", "Could not copy the selection. Select text in the source application first."),
        ["ClipboardUnavailable"] = ("کلیپ‌بورد در دسترس نبود. دوباره امتحان کنید.", "The clipboard was unavailable. Try again."),
        ["ReleaseHotkey"] = ("کلیدهای میانبر را رها کنید و دوباره امتحان کنید.", "Release the shortcut keys and try again."),
        ["SelectionChanged"] = ("پنجره یا انتخاب متن عوض شده است. متن را دوباره انتخاب و ترجمه کنید.", "The window or text selection changed. Select the text again and translate it."),
        ["CannotSendKeys"] = ("ویندوز ارسال کلید به این پنجره را نپذیرفت.", "Windows blocked sending keystrokes to this window."),
        ["ModelHashError"] = ("اعتبار فایل مدل تأیید نشد. دریافت مدل را دوباره امتحان کنید.", "Could not verify the model file. Download it again."),
        ["GetLocalModels"] = ("در تنظیمات ← گفتار و زیرنویس ← Whisper محلی، مدل‌ها را دریافت کنید.", "Download the models under Settings → Speech & subtitles → Local Whisper."),
        ["WhisperModelError"] = ("موتور Whisper محلی مدل را اجرا نکرد. مدل‌ها و پیش‌نیازهای ویندوز را بررسی کنید.", "Local Whisper could not run the model. Check the models and Windows prerequisites."),
        ["SileroModelError"] = ("تشخیص گفتار · Silero — مدل روی این سیستم اجرا نشد. مدل‌ها و پیش‌نیازهای ویندوز را بررسی کنید.", "Voice activity detection · Silero — the model could not run. Check the models and Windows prerequisites."),
        ["UnsupportedAudio"] = ("قالب صوتی دستگاه پشتیبانی نمی‌شود.", "The device audio format is unsupported."),
        ["AudioStopped"] = ("دریافت صدا متوقف شد. دستگاه صوتی را بررسی کنید.", "Audio capture stopped. Check the audio device."),
        ["LoopbackError"] = ("دریافت صدای خروجی ممکن نبود. دستگاه پخش پیش‌فرض را بررسی کنید.", "Could not capture system audio. Check the default playback device."),
        ["MicrophoneError"] = ("دریافت صدای میکروفون ممکن نبود. دستگاه ضبط پیش‌فرض و دسترسی میکروفون را بررسی کنید.", "Could not capture microphone audio. Check the default recording device and microphone permissions."),
        ["EmptyText"] = ("متنی برای ترجمه وجود ندارد.", "There is no text to translate."),
        ["TextTooLong"] = ("متن را به بخش‌های حداکثر ۵۰۰۰ نویسه‌ای تقسیم کنید.", "Split the text into sections of up to 5,000 characters."),
        ["TranslationStage"] = ("ترجمهٔ متن", "Text translation"),
        ["NoTranslation"] = ("سرویس ترجمه‌ای برنگرداند.", "The service returned no translation."),
        ["HttpsRequired"] = ("نشانی سرویس باید HTTPS باشد. HTTP فقط برای سرور همین دستگاه مجاز است.", "The service URL must use HTTPS. HTTP is allowed only for a server on this device."),
        ["UnreadableKey"] = ("کلید ذخیره‌شده خوانده نشد. آن را دوباره در تنظیمات وارد کنید.", "Could not read the saved key. Re-enter it in Settings."),
        ["MissingTranslationKey"] = ("کلید API سرویس متن را در تنظیمات ← ترجمه وارد کنید.", "Enter the translation API key under Settings → Translation."),
        ["MissingModel"] = ("نام مدل سرویس فعال را در تنظیمات وارد کنید.", "Enter a model name for the active service in Settings."),
        ["AccessDenied"] = ("سرویس دسترسی را رد کرد ({0}). کلید، مجوز و منطقه را بررسی کنید.", "The service denied access ({0}). Check the key, permissions, and region."),
        ["RetryAfter"] = ("محدودیت API فعال است. پس از {0:0} ثانیه دوباره امتحان کنید.", "The API is rate-limited. Try again in {0:0} seconds."),
        ["RateLimited"] = ("محدودیت درخواست یا سهمیه API پر شده است.", "The API request limit or quota has been reached."),
        ["RequestRejected"] = ("سرویس درخواست را نپذیرفت ({0}). نشانی، مدل و زبان را بررسی کنید.", "The service rejected the request ({0}). Check the URL, model, and language."),
        ["ServiceUnavailable"] = ("سرویس موقتاً در دسترس نیست (HTTP 503).", "The service is temporarily unavailable (HTTP 503)."),
        ["HttpError"] = ("سرویس پاسخ موفق نداد (HTTP {0}).", "The service returned an error (HTTP {0})."),
        ["ProviderTimeout"] = ("مهلت پاسخ سرویس تمام شد. دوباره امتحان کنید.", "The service timed out. Try again."),
        ["ProviderNetworkError"] = ("ارتباط با سرویس برقرار نشد. اینترنت و نشانی سرویس را بررسی کنید.", "Could not reach the service. Check your internet connection and the service URL."),
        ["ProviderResponseError"] = ("ساختار پاسخ سرویس معتبر نبود. تنظیمات سرویس یا مدل را بررسی کنید.", "The service returned an invalid response. Check the service settings or model."),
        ["TranscriptionStage"] = ("تبدیل گفتار به متن", "Speech to text"),
        ["LocalWhisper"] = ("Whisper محلی", "Local Whisper"),
        ["RemoteWhisper"] = ("Whisper (سرور)", "Whisper (server)"),
        ["MissingGroqKey"] = ("کلید Groq را در تنظیمات ← گفتار و زیرنویس وارد کنید.", "Enter the Groq API key under Settings → Speech & subtitles."),
        ["MissingWhisperKey"] = ("کلید Whisper را در تنظیمات ← گفتار و زیرنویس وارد کنید.", "Enter the Whisper API key under Settings → Speech & subtitles."),
        ["EncryptError"] = ("ویندوز نتوانست کلید API را رمزگذاری کند.", "Windows could not encrypt the API key."),
        ["GroqKeysOpenError"] = ("صفحهٔ کلیدهای Groq باز نشد. در مرورگر به console.groq.com/keys بروید.", "Could not open the Groq key page. Visit console.groq.com/keys in your browser."),
        ["ModelsDownloading"] = ("در حال دریافت و بررسی مدل‌ها…", "Downloading and verifying models…"),
        ["ModelsReady"] = ("مدل‌ها آماده‌اند. تبدیل صدا به متن روی دستگاه انجام می‌شود.", "Models are ready. Speech is transcribed on this device."),
        ["ModelsNeeded"] = ("مدل انتخاب‌شده را برای تبدیل آفلاین گفتار دریافت کنید.", "Download the selected model for offline transcription."),
        ["RedownloadModels"] = ("بررسی و دریافت دوبارهٔ مدل‌ها", "Verify and download models again"),
        ["DownloadSmall"] = ("دریافت مدل · حدود ۱۹۱ مگابایت", "Download model · about 191 MB"),
        ["ModelDownloadError"] = ("دریافت مدل‌ها کامل نشد. اینترنت و دسترسی پوشه را بررسی کنید.", "Model download did not finish. Check your internet connection and folder permissions."),
        ["InvalidProviderUrl"] = ("نشانی این سرویس معتبر نیست. از HTTPS یا HTTP روی localhost استفاده کنید.", "Invalid service URL. Use HTTPS or HTTP on localhost."),
        ["VoiceMissing"] = ("در تنظیمات Windows ← زمان و زبان ← گفتار، صدای «{0}» را اضافه کنید.", "Add a {0} voice in Windows Settings → Time & language → Speech."),
        ["VoicePlaybackError"] = ("خواندن متن انجام نشد. خروجی صدا و گویندهٔ ویندوز را بررسی کنید.", "Could not read the text aloud. Check the Windows voice and audio output."),
        ["Language_auto"] = ("تشخیص خودکار", "Auto-detect"),
        ["Language_fa"] = ("فارسی", "Persian"),
        ["Language_en"] = ("انگلیسی", "English"),
        ["Language_ar"] = ("عربی", "Arabic"),
        ["Language_tr"] = ("ترکی", "Turkish"),
        ["Language_de"] = ("آلمانی", "German"),
        ["Language_fr"] = ("فرانسوی", "French"),
        ["Language_es"] = ("اسپانیایی", "Spanish"),
        ["Language_it"] = ("ایتالیایی", "Italian"),
        ["Language_ru"] = ("روسی", "Russian"),
        ["Language_sv"] = ("سوئدی", "Swedish"),
        ["Language_hi"] = ("هندی", "Hindi"),
        ["Language_zh-Hans"] = ("چینی ساده", "Chinese (simplified)"),
        ["Language_ja"] = ("ژاپنی", "Japanese"),
        ["Language_ko"] = ("کره‌ای", "Korean"),
        ["Language_ur"] = ("اردو", "Urdu"),
        ["Language_he"] = ("عبری", "Hebrew"),
    };

    private UiText() { }

    public static UiText Current { get; } = new();
    public string Language { get; private set; } = "fa";
    public event PropertyChangedEventHandler? PropertyChanged;

    public static string Get(string key) => Translate(key, Current.Language);
    public static string Format(string key, params object?[] values) =>
        string.Format(Get(key), values);

    public static string LanguageName(Language language, string? uiLanguage = null) =>
        Strings.TryGetValue($"Language_{language.Code}", out var names)
            ? (uiLanguage ?? Current.Language) == "en" ? names.English : names.Persian
            : language.Code;

    private static string Translate(string key, string language)
    {
        var text = Strings[key];
        return language == "en" ? text.English : text.Persian;
    }

    internal static void FillResources(ResourceDictionary resources, string language)
    {
        bool english = language == "en";
        resources["UiDirection"] = english ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        resources["UiCulture"] = XmlLanguage.GetLanguage(english ? "en-US" : "fa-IR");
        foreach (var (key, text) in Strings)
            resources[$"Ui_{key}"] = english ? text.English : text.Persian;
    }

    public static void Apply(ResourceDictionary applicationResources, string language)
    {
        language = language == "en" ? "en" : "fa";
        var dictionaries = applicationResources.MergedDictionaries;
        for (int index = 0; index < dictionaries.Count; index++)
        {
            if (dictionaries[index] is not UiResources existing || existing.Language == language)
                continue;
            dictionaries[index] = new UiResources(language);
            break;
        }
        if (Current.Language == language)
            return;
        Current.Language = language;
        Current.PropertyChanged?.Invoke(Current, new(nameof(Language)));
    }
}

public sealed class UiResources : ResourceDictionary
{
    public UiResources() : this("fa") { }

    internal UiResources(string language)
    {
        Language = language;
        UiText.FillResources(this, language);
    }

    internal string Language { get; }
}

public sealed class LanguageLabel : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values[0] is Language language && values[1] is string uiLanguage
            ? UiText.LanguageName(language, uiLanguage) : "";

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
