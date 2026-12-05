using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using LostSignal;

public sealed class SettingsScreen : MonoBehaviour
{
    [SerializeField] private Sprite menuBackground;

    private PanelSettings panelSettings;
    private VisualElement activePage;
    private Button activeTab;

    private void Awake()
    {
        UnityEngine.Cursor.lockState = CursorLockMode.None;
        UnityEngine.Cursor.visible = true;
        panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
        panelSettings.scaleMode = PanelScaleMode.ScaleWithScreenSize;
        panelSettings.referenceResolution = new Vector2Int(960, 600);
        panelSettings.match = .5f;
        panelSettings.themeStyleSheet = Resources.Load<ThemeStyleSheet>("FieldReceiverTheme");

        var host = new GameObject("Settings UI");
        host.SetActive(false);
        host.transform.SetParent(transform, false);
        var document = host.AddComponent<UIDocument>();
        document.panelSettings = panelSettings;
        host.SetActive(true);

        var screen = document.rootVisualElement;
        AddButtonStyles(screen);
        screen.style.flexGrow = 1;
        screen.style.backgroundColor = new Color(.055f, .10f, .105f);
        if (menuBackground)
        {
            screen.style.backgroundImage = new StyleBackground(menuBackground);
            screen.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Contain);
            screen.style.backgroundPositionX = new BackgroundPosition(BackgroundPositionKeyword.Center);
            screen.style.backgroundPositionY = new BackgroundPosition(BackgroundPositionKeyword.Center);
            screen.style.backgroundRepeat = new BackgroundRepeat(Repeat.NoRepeat, Repeat.NoRepeat);
        }
        screen.style.color = new Color(.89f, .94f, .91f);
        screen.style.alignItems = Align.Center;
        screen.style.justifyContent = Justify.Center;

        var frame = new VisualElement();
        frame.style.width = Length.Percent(94);
        frame.style.maxWidth = 780;
        frame.style.height = 390;
        frame.style.maxHeight = Length.Percent(94);
        frame.style.backgroundColor = new Color(.075f, .145f, .145f, .95f);
        frame.style.paddingLeft = frame.style.paddingRight = 22;
        frame.style.paddingTop = frame.style.paddingBottom = 18;
        screen.Add(frame);

        var brand = new Label("LOST SIGNAL");
        brand.style.color = new Color(.64f, .79f, .73f);
        frame.Add(brand);
        var title = new Label("Settings");
        title.style.fontSize = 30;
        title.style.unityFontStyleAndWeight = FontStyle.Bold;
        title.style.marginBottom = 14;
        frame.Add(title);

        var body = new VisualElement();
        body.style.flexDirection = FlexDirection.Row;
        body.style.flexGrow = 1;
        body.style.flexShrink = 1;
        body.style.flexBasis = 0;
        body.style.minHeight = 0;
        frame.Add(body);
        var tabs = new VisualElement();
        tabs.style.width = Length.Percent(25);
        tabs.style.marginRight = 14;
        body.Add(tabs);
        var scroll = new ScrollView();
        scroll.style.flexGrow = 1;
        scroll.style.flexBasis = 0;
        scroll.style.minWidth = 0;
        body.Add(scroll);

        var draft = GameSettings.Current;
        var defaults = new GameSettings.Values();
        var options = AddTab(tabs, scroll, "Options", true);
        AddChoice(options, "Play Mode", draft.PlayMode, defaults.PlayMode, value => draft.PlayMode = value, "Cozy Mode", "Mystery Mode", "Horror Mode");
        AddChoice(options, "Subtitles", draft.Subtitles ? "On" : "Off", "On", value => draft.Subtitles = value == "On", "On", "Off");
        AddChoice(options, "Default Camera", draft.DefaultCamera, defaults.DefaultCamera, value => draft.DefaultCamera = value, "Third Person", "First Person");
        AddChoice(options, "Minimap", draft.Minimap ? "On" : "Off", "On", value => draft.Minimap = value == "On", "On", "Off");

        var audio = AddTab(tabs, scroll, "Audio");
        AddVolume(audio, "Master", draft.MasterVolume, value => draft.MasterVolume = value);
        AddVolume(audio, "Music", draft.MusicVolume, value => draft.MusicVolume = value);
        AddVolume(audio, "SFX", draft.SfxVolume, value => draft.SfxVolume = value);
        AddVolume(audio, "UI", draft.UiVolume, value => draft.UiVolume = value);

        var video = AddTab(tabs, scroll, "Video");
        AddChoice(video, "Display Mode", draft.DisplayMode, defaults.DisplayMode, value => draft.DisplayMode = value, "Borderless", "Fullscreen", "Windowed");
        AddChoice(video, "Resolution", draft.Resolution, defaults.Resolution, value => draft.Resolution = value, "Native", "1920 × 1080", "2560 × 1440", "1280 × 720");
        AddChoice(video, "Graphics Quality", draft.GraphicsQuality, defaults.GraphicsQuality, value => draft.GraphicsQuality = value, "Low", "Medium", "High");
        AddChoice(video, "Frame Rate Limit", draft.FrameRateLimit, defaults.FrameRateLimit, value => draft.FrameRateLimit = value, "30 FPS", "60 FPS", "120 FPS", "Unlimited");

        var footer = new VisualElement();
        footer.style.flexDirection = FlexDirection.Row;
        footer.style.justifyContent = Justify.FlexEnd;
        footer.style.marginTop = 12;
        footer.style.flexShrink = 0;
        frame.Add(footer);
        var cancel = new Button(() => SceneManager.LoadScene("MainMenu")) { text = "Cancel" };
        var saveStatus = new Label();
        saveStatus.style.flexGrow = 1;
        saveStatus.style.whiteSpace = WhiteSpace.Normal;
        footer.Add(saveStatus);
        StyleButton(cancel);
        footer.Add(cancel);
        var apply = new Button(() =>
        {
            if (GameSettings.TrySave(draft, out string error))
                saveStatus.text = "Settings saved.";
            else
            {
                saveStatus.text = "Could not save settings.";
                Debug.LogWarning($"Could not save settings. {error}");
            }
        }) { text = "Apply" };
        StyleButton(apply);
        footer.Add(apply);
    }

    private VisualElement AddTab(VisualElement tabs, ScrollView scroll, string name, bool selected = false)
    {
        var page = new VisualElement();
        Button tab = new Button { text = name };
        StyleButton(tab);
        tab.style.height = 38;
        tab.clicked += () => Select(tab, page, scroll);
        tabs.Add(tab);
        scroll.Add(page);
        page.style.display = DisplayStyle.None;
        if (selected) Select(tab, page, scroll);
        return page;
    }

    private void Select(Button tab, VisualElement page, ScrollView scroll)
    {
        if (activePage != null) activePage.style.display = DisplayStyle.None;
        activeTab?.RemoveFromClassList("settings-button--selected");
        activePage = page;
        activeTab = tab;
        page.style.display = DisplayStyle.Flex;
        tab.AddToClassList("settings-button--selected");
        scroll.scrollOffset = Vector2.zero;
    }

    internal static void AddButtonStyles(VisualElement root)
    {
        var stylesheet = Resources.Load<StyleSheet>("SettingsButtons");
        if (stylesheet) root.styleSheets.Add(stylesheet);
    }

    internal static void StyleButton(Button button) => button.AddToClassList("settings-button");

    internal static void AddChoice(VisualElement page, string label, string current, string fallback, Action<string> changed, params string[] choices)
    {
        int selected = Array.IndexOf(choices, current);
        if (selected < 0) selected = Mathf.Max(0, Array.IndexOf(choices, fallback));
        var field = new DropdownField(label, new List<string>(choices), selected);
        changed(field.value);
        field.RegisterValueChangedCallback(change => changed(change.newValue));
        field.style.marginBottom = 12;
        page.Add(field);
    }

    internal static void AddVolume(VisualElement page, string label, int initial, Action<int> changed)
    {
        var slider = new SliderInt($"{label}  {initial}%", 0, 100) { value = initial };
        slider.style.marginBottom = 12;
        slider.RegisterValueChangedCallback(change =>
        {
            slider.label = $"{label}  {change.newValue}%";
            changed(change.newValue);
        });
        page.Add(slider);
    }

    private void OnDestroy()
    {
        if (panelSettings) Destroy(panelSettings);
    }
}
