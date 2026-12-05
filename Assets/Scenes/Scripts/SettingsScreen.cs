using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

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

        var options = AddTab(tabs, scroll, "Options", true);
        AddChoice(options, "Play Mode", 0, "Cozy Mode", "Mystery Mode", "Horror Mode");
        AddChoice(options, "Subtitles", 0, "On", "Off");
        AddChoice(options, "Default Camera", 0, "Third Person", "First Person");
        AddChoice(options, "Minimap", 0, "On", "Off");

        var audio = AddTab(tabs, scroll, "Audio");
        AddVolume(audio, "Master", 100);
        AddVolume(audio, "Music", 75);
        AddVolume(audio, "SFX", 90);
        AddVolume(audio, "UI", 80);

        var video = AddTab(tabs, scroll, "Video");
        AddChoice(video, "Display Mode", 0, "Borderless", "Fullscreen", "Windowed");
        AddChoice(video, "Resolution", 0, "Native", "1920 × 1080", "2560 × 1440", "1280 × 720");
        AddChoice(video, "Graphics Quality", 1, "Low", "Medium", "High");
        AddChoice(video, "Frame Rate Limit", 1, "30 FPS", "60 FPS", "120 FPS", "Unlimited");

        var footer = new VisualElement();
        footer.style.flexDirection = FlexDirection.Row;
        footer.style.justifyContent = Justify.FlexEnd;
        footer.style.marginTop = 12;
        footer.style.flexShrink = 0;
        frame.Add(footer);
        var cancel = new Button(() => SceneManager.LoadScene("MainMenu")) { text = "Cancel" };
        footer.Add(cancel);
        var apply = new Button { text = "Apply", tooltip = "Settings are preview only." };
        apply.SetEnabled(false);
        footer.Add(apply);
    }

    private VisualElement AddTab(VisualElement tabs, ScrollView scroll, string name, bool selected = false)
    {
        var page = new VisualElement();
        Button tab = new Button { text = name };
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
        if (activeTab != null) activeTab.style.backgroundColor = StyleKeyword.Null;
        activePage = page;
        activeTab = tab;
        page.style.display = DisplayStyle.Flex;
        tab.style.backgroundColor = new Color(.16f, .32f, .27f);
        scroll.scrollOffset = Vector2.zero;
    }

    private static void AddChoice(VisualElement page, string label, int selected, params string[] choices)
    {
        var field = new DropdownField(label, new List<string>(choices), selected);
        field.style.marginBottom = 12;
        page.Add(field);
    }

    private static void AddVolume(VisualElement page, string label, int initial)
    {
        var slider = new SliderInt($"{label}  {initial}%", 0, 100) { value = initial };
        slider.style.marginBottom = 12;
        slider.RegisterValueChangedCallback(change => slider.label = $"{label}  {change.newValue}%");
        page.Add(slider);
    }

    private void OnDestroy()
    {
        if (panelSettings) Destroy(panelSettings);
    }
}
