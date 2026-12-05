using System;
using LostSignal;
using UnityEngine;
using UnityEngine.UIElements;

namespace KeepDriving
{
    internal sealed class RuntimeSettingsPanel : IDisposable
    {
        private readonly PanelSettings settings;
        private readonly GameObject host;
        private readonly VisualElement overlay;

        private readonly VisualElement pauseMenu;
        private readonly VisualElement panel;
        private readonly Action resume;
        public bool IsOpen { get; private set; }

        public RuntimeSettingsPanel(Transform parent, Action resume, Action returnToMenu, Action quit)
        {
            this.resume = resume;
            settings = ScriptableObject.CreateInstance<PanelSettings>();
            settings.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            settings.referenceResolution = new Vector2Int(960, 600);
            settings.match = .5f;
            settings.themeStyleSheet = Resources.Load<ThemeStyleSheet>("FieldReceiverTheme");

            host = new GameObject("Gameplay Settings");
            host.SetActive(false);
            host.transform.SetParent(parent, false);
            var document = host.AddComponent<UIDocument>();
            document.panelSettings = settings;
            host.SetActive(true);

            overlay = document.rootVisualElement;
            SettingsScreen.AddButtonStyles(overlay);
            overlay.style.flexGrow = 1;
            overlay.style.alignItems = Align.Center;
            overlay.style.justifyContent = Justify.Center;
            overlay.style.display = DisplayStyle.None;
            overlay.style.backgroundColor = new Color(0f, 0f, 0f, .18f);

            pauseMenu = CreatePanel(320);
            overlay.Add(pauseMenu);
            AddTitle(pauseMenu, "Paused");
            AddMenuButton("Resume", resume);
            AddMenuButton("Settings", ShowSettings);
            AddMenuButton("Return to Main Menu", returnToMenu);
            AddMenuButton("Quit", quit);

            panel = CreatePanel(780);
            panel.style.height = 390;
            overlay.Add(panel);
        }

        private void AddMenuButton(string text, Action action)
        {
            var button = new Button(action) { text = text };
            SettingsScreen.StyleButton(button);
            button.style.height = 38;
            button.style.marginBottom = 6;
            pauseMenu.Add(button);
        }

        private static VisualElement CreatePanel(float width)
        {
            var panel = new VisualElement();
            panel.style.width = Length.Percent(94);
            panel.style.maxWidth = width;
            panel.style.maxHeight = Length.Percent(94);
            panel.style.paddingTop = panel.style.paddingBottom = 18;
            panel.style.paddingLeft = panel.style.paddingRight = 22;
            panel.style.backgroundColor = new Color(.075f, .145f, .145f, .95f);
            panel.style.color = new Color(.89f, .94f, .91f);
            return panel;
        }

        private static void AddTitle(VisualElement panel, string text, int size = 25)
        {
            var title = new Label(text);
            title.style.fontSize = size;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.marginBottom = 12;
            panel.Add(title);
        }

        private void ShowSettings()
        {
            pauseMenu.style.display = DisplayStyle.None;
            panel.style.display = DisplayStyle.Flex;
            panel.Clear();
            var brand = new Label("LOST SIGNAL");
            brand.style.color = new Color(.64f, .79f, .73f);
            panel.Add(brand);
            AddTitle(panel, "Settings", 30);

            var body = new VisualElement();
            body.style.flexDirection = FlexDirection.Row;
            body.style.flexGrow = 1;
            body.style.flexBasis = 0;
            body.style.minHeight = 0;
            panel.Add(body);
            var tabs = new VisualElement();
            tabs.style.width = Length.Percent(25);
            tabs.style.marginRight = 14;
            body.Add(tabs);
            var scroll = new ScrollView();
            scroll.style.flexGrow = 1;
            scroll.style.flexBasis = 0;
            scroll.style.minWidth = 0;
            body.Add(scroll);

            void Select(Button selected, VisualElement page)
            {
                foreach (var child in tabs.Children())
                    child.EnableInClassList("settings-button--selected", child == selected);
                foreach (var child in scroll.contentContainer.Children())
                    child.style.display = child == page ? DisplayStyle.Flex : DisplayStyle.None;
                scroll.scrollOffset = Vector2.zero;
            }

            VisualElement AddTab(string text, bool selected = false)
            {
                var page = new VisualElement();
                page.style.display = DisplayStyle.None;
                scroll.Add(page);
                var button = new Button { text = text };
                SettingsScreen.StyleButton(button);
                button.style.height = 38;
                button.clicked += () => Select(button, page);
                tabs.Add(button);
                if (selected) Select(button, page);
                return page;
            }

            var options = AddTab("Options", true);
            var audio = AddTab("Audio");
            var video = AddTab("Video");
            var status = new Label();
            status.style.whiteSpace = WhiteSpace.Normal;
            var draft = GameSettings.Current;
            SettingsScreen.AddChoice(options, "Subtitles", draft.Subtitles ? "On" : "Off", "On",
                value => draft.Subtitles = value == "On", "On", "Off");
            SettingsScreen.AddVolume(audio, "Master", draft.MasterVolume, value => draft.MasterVolume = value);
            SettingsScreen.AddVolume(audio, "Music", draft.MusicVolume, value => draft.MusicVolume = value);
            SettingsScreen.AddVolume(audio, "SFX", draft.SfxVolume, value => draft.SfxVolume = value);
            SettingsScreen.AddVolume(audio, "UI", draft.UiVolume, value => draft.UiVolume = value);
            SettingsScreen.AddChoice(video, "Graphics Quality", draft.GraphicsQuality, new GameSettings.Values().GraphicsQuality,
                value => draft.GraphicsQuality = value, "Low", "Medium", "High");

            var footer = new VisualElement();
            footer.style.flexDirection = FlexDirection.Row;
            footer.style.alignItems = Align.Center;
            footer.style.marginTop = 12;
            footer.style.flexShrink = 0;
            status.style.flexGrow = 1;
            footer.Add(status);
            var cancel = new Button(resume) { text = "Cancel" };
            SettingsScreen.StyleButton(cancel);
            footer.Add(cancel);
            var apply = new Button(() =>
            {
                if (GameSettings.TrySave(draft, out string error)) resume();
                else
                {
                    status.text = "Could not save settings.";
                    Debug.LogWarning($"Could not save gameplay settings. {error}");
                }
            }) { text = "Apply" };
            SettingsScreen.StyleButton(apply);
            footer.Add(apply);
            panel.Add(footer);
        }

        public void Open()
        {
            IsOpen = true;
            pauseMenu.style.display = DisplayStyle.Flex;
            panel.style.display = DisplayStyle.None;
            pauseMenu.Q<Button>()?.Focus();
            overlay.style.display = DisplayStyle.Flex;
        }

        public void Close()
        {
            IsOpen = false;
            panel.Clear();
            overlay.style.display = DisplayStyle.None;
        }

        public void Dispose()
        {
            UnityEngine.Object.Destroy(host);
            UnityEngine.Object.Destroy(settings);
        }
    }
}
