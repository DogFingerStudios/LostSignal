using UnityEngine;
using UnityEngine.UIElements;

namespace KeepDriving
{
    internal sealed class FieldReceiverUI
    {
        enum Page { Position, Signals, Nodes }
        enum View { Waveform, Strength, Timing }
        enum SortField { Name, Strength }

        // Received power and display metadata belong to the acquisition, not the transmitted packet.
        readonly struct Acquisition
        {
            public readonly NodeSignal Packet;
            public readonly string Label, Detail;
            public readonly float ReceivedDbm;

            //public Acquisition(string label, string detail, float receivedDbm, double frequencyHz, double transmitTimeMs)
            //{
            //    Packet = new NodeSignal { FrequencyHz = frequencyHz, TransmitTimeMs = transmitTimeMs, PowerDbm = 40 };
            //    Label = label;
            //    Detail = detail;
            //    ReceivedDbm = receivedDbm;
            //}

            public Acquisition(Node node, string detail, float receivedDbm, double frequencyHz, double transmitTimeMs)
            {
                Packet = new NodeSignal { FrequencyHz = frequencyHz, TransmitTimeMs = transmitTimeMs, PowerDbm = 40 };
                Label = node.NodeName;
                Detail = "This is a detail";
                //Label = label;
                //Detail = detail;
                ReceivedDbm = receivedDbm;
            }
        }

        static readonly Color Ink = new(.82f, .91f, .85f);
        static readonly Color Muted = new(.62f, .73f, .67f);
        static readonly Color Green = new(.62f, .94f, .73f);
        static readonly Color Screen = new(.06f, .12f, .10f);
        static readonly Color Edge = new(.29f, .40f, .35f);
        static readonly Color Body = new(.09f, .16f, .14f);

        //static readonly (string Name, int RangeKm, int BatteryCount)[] MockNodes =
        //{
        //    ("HC-009", 18, 2), ("HC-017", 24, 3), ("HC-6666", 16, 2),
        //    ("HC-031", 12, 1), ("HC-042", 21, 3), ("HC-056", 15, 2)
        //};

        readonly PanelSettings settings;
        readonly GameObject host;
        readonly VisualElement overlay, plot;
        readonly ScrollView list;
        readonly VisualElement positionPage, signalsPage, nodesPage;
        readonly Button positionTab, signalsTab, nodesTab;
        readonly Label reading, scale, signalHeading;
        readonly Button[] tabs = new Button[3];
        Acquisition[] signals;
        Button[] signalButtons;
        readonly (Label Up, Label Down) nameArrows, strengthArrows;
        SortField sortField = SortField.Strength;
        bool ascending;
        int selected;
        View view;

        public bool IsOpen { get; private set; }

        public FieldReceiverUI(Transform parent)
        {
            settings = ScriptableObject.CreateInstance<PanelSettings>();
            settings.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            settings.referenceResolution = new Vector2Int(960, 600);
            settings.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
            settings.match = .5f;
            settings.themeStyleSheet = Resources.Load<ThemeStyleSheet>("FieldReceiverTheme");

            host = new GameObject("HCA Field Receiver");
            host.SetActive(false);
            host.transform.SetParent(parent, false);
            var document = host.AddComponent<UIDocument>();
            document.panelSettings = settings;
            host.SetActive(true);
            overlay = document.rootVisualElement;
            overlay.style.flexGrow = 1;
            overlay.style.alignItems = Align.Center;
            overlay.style.justifyContent = Justify.Center;
            overlay.style.backgroundColor = new Color(0, 0, 0, .65f);
            overlay.style.display = DisplayStyle.None;

            var instrument = new VisualElement();
            instrument.style.width = Length.Percent(94);
            instrument.style.maxWidth = 760;
            instrument.style.height = 460;
            instrument.style.maxHeight = Length.Percent(94);
            Frame(instrument, Body, 16);
            overlay.Add(instrument);

            var header = Row(instrument);
            header.style.flexShrink = 0;
            var title = new VisualElement();
            header.Add(title);
            AddLabel(title, "HCA FIELD RECEIVER", 23, Ink, true);
            AddLabel(title, "MODEL R-8  |  HORIZON CHAIN AUTHORITY", 11, Muted);
            AddLabel(header, "ONLINE", 12, Green, true);

            var pageTabs = Row(instrument);
            pageTabs.style.justifyContent = Justify.FlexStart;
            pageTabs.style.marginTop = 8;
            pageTabs.style.marginBottom = 8;
            pageTabs.style.flexShrink = 0;
            positionTab = AddButton(pageTabs, "Position", () => ShowPage(Page.Position));
            signalsTab = AddButton(pageTabs, "Signals", () => ShowPage(Page.Signals));
            nodesTab = AddButton(pageTabs, "Nodes", () => ShowPage(Page.Nodes));

            var pageViewport = new ScrollView(ScrollViewMode.Vertical)
            {
                verticalScrollerVisibility = ScrollerVisibility.Hidden
            };
            pageViewport.style.flexGrow = 1;
            pageViewport.style.flexBasis = 0;
            instrument.Add(pageViewport);

            positionPage = new VisualElement();
            pageViewport.Add(positionPage);
            var fix = new VisualElement();
            Frame(fix, Screen, 8);
            positionPage.Add(fix);
            var fixHeader = Row(fix);
            AddLabel(fixHeader, "CURRENT POSITION", 13, Ink, true);
            AddLabel(fixHeader, "VALID FIX", 12, Green, true);
            var coordinates = Row(fix);
            AddMetric(coordinates, "EASTING", "128.417 km", 21);
            AddMetric(coordinates, "NORTHING", "064.832 km", 21);
            var metrics = Row(fix);
            AddMetric(metrics, "EST. ERROR", "±0.7 mi", 14);
            AddMetric(metrics, "REFERENCES", "3 nodes", 14);
            AddMetric(metrics, "FIX QUALITY", "GOOD", 14);

            signalsPage = new VisualElement();
            pageViewport.Add(signalsPage);
            var diagnostics = Row(signalsPage);
            var acquisitions = new VisualElement { style = { flexGrow = 1, flexBasis = 220, marginRight = 12 } };
            diagnostics.Add(acquisitions);
            signalHeading = AddLabel(acquisitions, "", 13, Ink, true);
            var sortHeader = Row(acquisitions);
            sortHeader.style.flexWrap = Wrap.NoWrap;
            sortHeader.style.height = 24;
            Frame(sortHeader, Screen, 0);
            const int signalInset = 10;
            sortHeader.style.paddingLeft = signalInset - 1;
            sortHeader.style.paddingRight = signalInset - 1;
            nameArrows = AddSortHeader(sortHeader, "NAME", SortField.Name, Justify.FlexStart);
            strengthArrows = AddSortHeader(sortHeader, "STRENGTH", SortField.Strength, Justify.FlexEnd);
            list = new ScrollView(ScrollViewMode.Vertical);
            list.style.height = 199;
            list.style.backgroundColor = Screen;
            acquisitions.Add(list);
            list.contentViewport.RegisterCallback<GeometryChangedEvent>(evt =>
                sortHeader.style.paddingRight = signalInset - 1 + Mathf.Max(0, list.layout.width - evt.newRect.width));
            StyleSignalScroller(list.verticalScroller);

            var analyzer = new VisualElement { style = { flexGrow = 1, flexBasis = 260 } };
            diagnostics.Add(analyzer);
            AddLabel(analyzer, "SIGNAL ANALYZER", 13, Ink, true);
            var tabRow = Row(analyzer);
            tabRow.style.justifyContent = Justify.FlexStart;
            for (int index = 0; index < tabs.Length; index++)
            {
                var targetView = (View)index;
                tabs[index] = AddButton(tabRow, targetView.ToString(), () => { view = targetView; RefreshAnalyzer(); });
                tabs[index].style.marginRight = 4;
            }
            reading = AddLabel(analyzer, "", 12, Ink);
            plot = new VisualElement();
            plot.style.height = 138;
            Frame(plot, Screen, 0);
            plot.generateVisualContent += DrawPlot;
            analyzer.Add(plot);
            scale = AddLabel(analyzer, "", 11, Muted);

            nodesPage = new VisualElement();
            pageViewport.Add(nodesPage);
            BuildNodeDirectory(nodesPage);
            ShowPage(Page.Position);

            var footer = Row(instrument);
            footer.style.marginTop = 8;
            footer.style.flexShrink = 0;
            AddLabel(footer, "HCA / FIELD SYSTEMS / R8", 11, Muted);
            AddLabel(footer, "I / ESC  CLOSE", 11, Muted);
        }

        void ShowPage(Page page)
        {
            positionPage.style.display = page == Page.Position ? DisplayStyle.Flex : DisplayStyle.None;
            signalsPage.style.display = page == Page.Signals ? DisplayStyle.Flex : DisplayStyle.None;
            nodesPage.style.display = page == Page.Nodes ? DisplayStyle.Flex : DisplayStyle.None;
            MarkSelected(positionTab, page == Page.Position);
            MarkSelected(signalsTab, page == Page.Signals);
            MarkSelected(nodesTab, page == Page.Nodes);
        }

        static void BuildNodeDirectory(VisualElement page)
        {
            var nodes = NodeManager.Instance.Nodes;
            var header = Row(page);
            AddLabel(header, "REGISTERED NODES", 13, Ink, true);
            AddLabel(header, $"{nodes.Count} example nodes", 11, Muted);

            var columns = Row(page);
            columns.style.alignItems = Align.FlexStart;
            columns.style.marginTop = 8;
            var directory = new ScrollView(ScrollViewMode.Vertical);
            directory.style.flexGrow = 1;
            directory.style.flexBasis = 165;
            directory.style.height = 222;
            directory.style.marginRight = 12;
            columns.Add(directory);

            var details = new VisualElement();
            details.style.flexGrow = 2;
            details.style.flexBasis = 220;
            Frame(details, Screen, 10);
            columns.Add(details);

            var heading = AddLabel(details, "Select a node to view its details.", 13, Ink, true);
            var fields = Row(details);
            fields.style.marginTop = 8;
            fields.style.display = DisplayStyle.None;
            Label range = AddMetric(fields, "SIGNAL RANGE", "", 14);
            Label batteries = AddMetric(fields, "BATTERY COUNT", "", 14);

            var powerFields = Row(details);
            powerFields.style.marginTop = 8;
            powerFields.style.display = DisplayStyle.None;
            Label capacity = AddMetric(powerFields, "BATTERY CAPACITY", "", 14);
            Label draw = AddMetric(powerFields, "POWER DRAW", "", 14);
            Label charge = AddMetric(powerFields, "BATTERY CHARGE", "", 14);

            Node selectedNode = null;
            void RefreshPower()
            {
                if (!selectedNode) return;

                var (capacityWh, chargeWh) = selectedNode.GetBatteryEnergy();
                capacity.text = $"{capacityWh:0.#} Wh";
                draw.text = $"{selectedNode.PowerDrawWatts:0.#} W";
                charge.text = capacityWh > 0
                    ? $"{chargeWh:0.#} Wh ({chargeWh / capacityWh:P0})"
                    : $"{chargeWh:0.#} Wh";
            }

            details.schedule.Execute(RefreshPower).Every(500);

            var buttons = new Button[nodes.Count];
            for (int index = 0; index < nodes.Count; index++)
            {
                int selection = index;
                var node = nodes[index];
                var button = AddButton(directory, node.NodeName, () =>
                {
                    for (int row = 0; row < buttons.Length; row++)
                        MarkSelected(buttons[row], row == selection);
                    heading.text = node.NodeName;
                    range.text = $"{node.Range} km";
                    batteries.text = node.BatteryCount.ToString();
                    selectedNode = node;
                    RefreshPower();
                    fields.style.display = DisplayStyle.Flex;
                    powerFields.style.display = DisplayStyle.Flex;
                });
                button.style.minHeight = 33;
                button.style.unityTextAlign = TextAnchor.MiddleLeft;
                MarkSelected(button, false);
                buttons[index] = button;
            }
        }

        static void StyleSignalScroller(Scroller scroller)
        {
            scroller.style.backgroundColor = Body;
            foreach (var arrow in new[] { scroller.lowButton, scroller.highButton })
                arrow.style.unityBackgroundImageTintColor = new Color(.48f, .63f, .55f);

            var dragger = scroller.slider.Q(className: "unity-base-slider__dragger");
            if (dragger != null)
                dragger.style.unityBackgroundImageTintColor = new Color(.56f, .74f, .64f);

            var tracker = scroller.slider.Q(className: "unity-base-slider__tracker");
            if (tracker != null)
                tracker.style.unityBackgroundImageTintColor = Edge;
        }

        Acquisition[] GetAcquisitions()
        {
            var nodes = NodeManager.Instance.Nodes;
            var acquisitions = new Acquisition[nodes.Count];
            for (int index = 0; index < nodes.Count; index++)
            {
                var node = nodes[index];
                acquisitions[index] = new Acquisition(node, "This is a detail", -40 - 5 * index, 86.2e3 + 3.2e3 * index, 1 + 2 * index);
            }
            return acquisitions;
        }

        (Label Up, Label Down) AddSortHeader(VisualElement parent, string title, SortField field, Justify alignment)
        {
            var button = new Button(() =>
            {
                ascending = sortField == field ? !ascending : field == SortField.Name;
                sortField = field;
                ApplySignalSort(selectFirst: false);
            });
            var style = button.style;
            style.backgroundColor = Color.clear;
            style.borderTopWidth = style.borderBottomWidth = style.borderLeftWidth = style.borderRightWidth = 0;
            style.marginTop = style.marginBottom = style.marginLeft = style.marginRight = 0;
            style.paddingTop = style.paddingBottom = style.paddingLeft = style.paddingRight = 0;
            style.minHeight = 0;
            style.flexDirection = FlexDirection.Row;
            style.alignItems = Align.Center;
            style.justifyContent = alignment;
            style.flexGrow = 1;
            button.RegisterCallback<FocusEvent>(_ => style.backgroundColor = Screen);
            button.RegisterCallback<BlurEvent>(_ => style.backgroundColor = Color.clear);
            parent.Add(button);
            AddLabel(button, title, 9, Ink, true);
            var up = AddLabel(button, "▲", 8, Muted);
            var down = AddLabel(button, "▼", 8, Muted);
            up.style.marginLeft = 3;
            down.style.marginLeft = 0;
            return (up, down);
        }

        void ApplySignalSort(bool selectFirst)
        {
            var order = new int[signals.Length];
            for (int index = 0; index < order.Length; index++)
                order[index] = index;
            System.Array.Sort(order, (left, right) =>
            {
                var a = signals[left];
                var b = signals[right];
                int comparison = sortField == SortField.Name
                    ? CompareSignalNames(a.Label, b.Label)
                    : a.ReceivedDbm.CompareTo(b.ReceivedDbm);
                return comparison == 0 ? left.CompareTo(right) : ascending ? comparison : -comparison;
            });
            foreach (int index in order)
                signalButtons[index].BringToFront();
            if (selectFirst && order.Length > 0)
                selected = order[0];
            list.scrollOffset = Vector2.zero;
            nameArrows.Up.style.color = sortField == SortField.Name && ascending ? Green : Muted;
            nameArrows.Down.style.color = sortField == SortField.Name && !ascending ? Green : Muted;
            strengthArrows.Up.style.color = sortField == SortField.Strength && ascending ? Green : Muted;
            strengthArrows.Down.style.color = sortField == SortField.Strength && !ascending ? Green : Muted;
        }

        static int CompareSignalNames(string a, string b)
        {
            bool aNumbered = TryReadNodeNumber(a, out int aNumber);
            bool bNumbered = TryReadNodeNumber(b, out int bNumber);
            if (aNumbered && bNumbered && aNumber != bNumber)
                return aNumber.CompareTo(bNumber);
            if (aNumbered != bNumbered)
                return aNumbered ? -1 : 1;
            return System.StringComparer.OrdinalIgnoreCase.Compare(a, b);
        }

        static bool TryReadNodeNumber(string name, out int number)
        {
            number = 0;
            return name != null && name.StartsWith("HC-", System.StringComparison.OrdinalIgnoreCase)
                && int.TryParse(name.Substring(3), out number);
        }

        public void Open()
        {
            signals = GetAcquisitions();

            signalHeading.text = $"ACQUIRED SIGNALS ({signals.Length})";
            list.Clear();
            signalButtons = new Button[signals.Length];
            for (int index = 0; index < signals.Length; index++)
            {
                int target = index;
                var signal = signals[index];
                var button = AddButton(list, "", () => { selected = target; RefreshAnalyzer(); });
                button.style.flexDirection = FlexDirection.Row;
                button.style.justifyContent = Justify.SpaceBetween;
                button.style.alignItems = Align.Center;
                var rowStyle = button.style;
                rowStyle.height = 30;
                rowStyle.minHeight = 30;
                rowStyle.flexShrink = 0;
                rowStyle.marginTop = rowStyle.marginBottom = rowStyle.marginLeft = rowStyle.marginRight = 0;
                rowStyle.paddingTop = rowStyle.paddingBottom = 0;
                rowStyle.paddingLeft = 8;
                rowStyle.paddingRight = 10;
                rowStyle.borderTopWidth = rowStyle.borderRightWidth = 0;
                rowStyle.borderLeftWidth = 2;
                rowStyle.borderBottomWidth = 1;
                rowStyle.borderBottomColor = new Color(Edge.r, Edge.g, Edge.b, .55f);
                rowStyle.borderTopLeftRadius = rowStyle.borderTopRightRadius = 0;
                rowStyle.borderBottomLeftRadius = rowStyle.borderBottomRightRadius = 0;
                var name = AddLabel(button, signal.Label, 12, Ink);
                name.style.flexShrink = 1;
                AddLabel(button, $"{signal.ReceivedDbm:0} dBm", 11, Muted).style.flexShrink = 0;
                signalButtons[index] = button;
            }
            ApplySignalSort(selectFirst: true);
            view = View.Waveform;
            list.scrollOffset = Vector2.zero;
            ShowPage(Page.Position);
            IsOpen = true;
            overlay.style.display = DisplayStyle.Flex;
            RefreshAnalyzer();
        }

        public void Close()
        {
            IsOpen = false;
            overlay.style.display = DisplayStyle.None;
        }

        public void Dispose()
        {
            Object.Destroy(host);
            Object.Destroy(settings);
        }

        //static Acquisition[] CreateStubAcquisitions() => new[]
        //{
        //    new Acquisition("HC-017", "Fix reference", -43, 86.2e3, 1),
        //    new Acquisition("HC-009", "Fix reference", -52, 89.4e3, 4),
        //    new Acquisition("Unregistered pulse detected", "Unknown source / phase stable", -58, 92.7e3, 7),
        //    new Acquisition("HC-024", "Fix reference", -61, 96.1e3, 10),
        //    new Acquisition("HC-031", "Acquired", -73, 99.5e3, 13),
        //    new Acquisition("HC-046", "Acquired", -86, 103.0e3, 16)
        //};

        void RefreshAnalyzer()
        {
            for (int index = 0; index < signalButtons.Length; index++)
            {
                bool active = index == selected;
                var row = signalButtons[index];
                row.style.backgroundColor = active ? new Color(.18f, .33f, .25f) : Screen;
                row.style.borderLeftColor = active ? Green : Color.clear;
            }
            for (int index = 0; index < tabs.Length; index++)
                MarkSelected(tabs[index], index == (int)view);
            if (signals.Length == 0)
            {
                reading.text = "No acquired signals";
                scale.text = "";
                plot.MarkDirtyRepaint();
                return;
            }
            var signal = signals[selected];
            reading.text = $"{signal.Label}  |  {signal.Detail}";
            scale.text = view switch
            {
                View.Waveform => "RELATIVE AMPLITUDE  |  0–20 ms",
                View.Strength => "−95 TO −35 dBm  |  0–30 s",
                _ => "PULSE STATE  |  0–100 ms"
            };
            plot.MarkDirtyRepaint();
        }

        void DrawPlot(MeshGenerationContext context)
        {
            var bounds = plot.contentRect;
            if (!IsOpen || signals.Length == 0 || bounds.width <= 0 || bounds.height <= 0) return;
            var painter = context.painter2D;
            painter.strokeColor = Edge;
            painter.lineWidth = 1;
            painter.BeginPath();
            for (int column = 1; column < 8; column++)
            {
                float x = bounds.xMin + bounds.width * column / 8;
                painter.MoveTo(new Vector2(x, bounds.yMin));
                painter.LineTo(new Vector2(x, bounds.yMax));
            }
            for (int row = 1; row < 4; row++)
            {
                float y = bounds.yMin + bounds.height * row / 4;
                painter.MoveTo(new Vector2(bounds.xMin, y));
                painter.LineTo(new Vector2(bounds.xMax, y));
            }
            painter.Stroke();

            painter.strokeColor = Green;
            painter.lineWidth = 1.6f;
            painter.BeginPath();
            float previousY = SampleY(0);
            painter.MoveTo(new Vector2(bounds.xMin, bounds.yMin + bounds.height * previousY));
            const int sampleCount = 160;
            for (int step = 1; step <= sampleCount; step++)
            {
                float time = step / (float)sampleCount;
                float x = Mathf.Lerp(bounds.xMin, bounds.xMax, time);
                float y = SampleY(time);
                if (view == View.Timing && previousY != y)
                    painter.LineTo(new Vector2(x, bounds.yMin + bounds.height * previousY));
                painter.LineTo(new Vector2(x, bounds.yMin + bounds.height * y));
                previousY = y;
            }
            painter.Stroke();
        }

        // Synthetic baseband trace for display. Raw carrier samples would need a higher sample rate.
        float SampleY(float time)
        {
            var signal = signals[selected];
            float frequency = (float)(signal.Packet.FrequencyHz / 1000);
            float phase = (float)signal.Packet.TransmitTimeMs;
            return view switch
            {
                View.Waveform => .5f - Mathf.InverseLerp(-95, -35, signal.ReceivedDbm) * .43f
                    * Mathf.Sin(time * frequency * .85f + phase) * (.72f + .28f * Mathf.Cos(time * 13)),
                View.Strength => 1 - Mathf.InverseLerp(-95, -35,
                    signal.ReceivedDbm + 3 * Mathf.Sin(time * 23 + phase) + 1.5f * Mathf.Cos(time * 59)),
                _ => Mathf.Repeat(time * 100 - phase, 18 + selected * 2) < 3.5f ? .21f : .79f
            };
        }

        static void MarkSelected(Button button, bool active)
        {
            button.style.backgroundColor = active ? new Color(.18f, .33f, .25f) : Screen;
            button.style.color = active ? Green : Ink;
            button.style.borderBottomColor = active ? Green : Edge;
        }

        static Button AddButton(VisualElement parent, string text, System.Action action)
        {
            var button = new Button(action) { text = text };
            button.style.fontSize = 12;
            button.style.minHeight = 28;
            parent.Add(button);
            return button;
        }

        static VisualElement Row(VisualElement parent)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.flexWrap = Wrap.Wrap;
            row.style.justifyContent = Justify.SpaceBetween;
            parent.Add(row);
            return row;
        }

        static Label AddMetric(VisualElement row, string caption, string value, int size)
        {
            var metric = new VisualElement();
            metric.style.marginRight = 12;
            row.Add(metric);
            AddLabel(metric, caption, 11, Muted);
            return AddLabel(metric, value, size, Ink, true);
        }

        static Label AddLabel(VisualElement parent, string text, int size, Color color, bool bold = false)
        {
            var label = new Label(text) { pickingMode = PickingMode.Ignore };
            label.style.fontSize = size;
            label.style.color = color;
            label.style.whiteSpace = WhiteSpace.Normal;
            if (bold) label.style.unityFontStyleAndWeight = FontStyle.Bold;
            parent.Add(label);
            return label;
        }

        static void Frame(VisualElement element, Color background, float padding)
        {
            var style = element.style;
            style.backgroundColor = background;
            style.paddingTop = style.paddingBottom = style.paddingLeft = style.paddingRight = padding;
            style.borderTopWidth = style.borderBottomWidth = style.borderLeftWidth = style.borderRightWidth = 1;
            style.borderTopColor = style.borderBottomColor = style.borderLeftColor = style.borderRightColor = Edge;
        }
    }
}
