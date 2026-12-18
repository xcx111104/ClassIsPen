using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PenBar
{
    /// <summary>
    /// 「随机选人」小窗：名单来自 birthdays.json（或导入的 txt/csv/粘贴文本）。
    /// 选人数（−/＋）→ 滚动名字 ~0.7 秒 → 定格结果 → 发给 ClassIsland 展示（命名管道 classisland.lottery），
    /// 同时本窗显示结果（ClassIsland 没开/没装插件也能看到）。
    /// 名单里有性别信息时（JSON 的 Gender 字段，或导入/粘贴时带「男：/女：」分段），多出一排「全部/男生/女生」筛选。
    /// 右上角「导入名单」有三种方式：自动查找 ClassIsland / 从文件导入 / 粘贴名单。
    /// </summary>
    internal sealed class LotteryWindow : Window
    {
        private const double W = 440;
        private static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Microsoft YaHei");
        private static readonly FontFamily NumFont = new FontFamily("Bahnschrift Light, Segoe UI Light, Microsoft YaHei UI");
        private static readonly Color CInk = Color.FromRgb(0x1F, 0x23, 0x29);
        private static readonly Color CSub = Color.FromRgb(0x4E, 0x59, 0x69);
        private static readonly Color CFaint = Color.FromRgb(0x85, 0x8F, 0x9E);
        private static readonly Color CRed = Color.FromRgb(0xD1, 0x3B, 0x3B);
        private static readonly Color CGreen = Color.FromRgb(0x1E, 0x9D, 0x62);
        private static readonly Color CBlue = Color.FromRgb(0x2F, 0x6F, 0xE8);
        private static readonly Color CSegBg = Color.FromRgb(0xF1, 0xF4, 0xF8);
        private static readonly Color CSegLine = Color.FromRgb(0xDF, 0xE4, 0xEC);

        private readonly Border _card;
        private readonly TextBlock _rosterTxt, _countTxt, _bigTxt, _hint, _sendHint, _leftTxt, _goTxt, _roundTxt;
        private readonly Border _resetBtn;
        private readonly StackPanel _pickPanel;
        private readonly StackPanel _genderRow;
        private readonly ScrollViewer _bigScroll;
        private readonly Border _minusBtn, _plusBtn, _leftBtn, _goBtn, _importBtn;
        private readonly Border _gAllBtn, _gMaleBtn, _gFemBtn;
        private readonly TextBlock _gAllTxt, _gMaleTxt, _gFemTxt;
        private readonly StackPanel _ciRow;
        private readonly System.Windows.Shapes.Ellipse _ciDot;
        private readonly TextBlock _ciTxt;
        private DispatcherTimer _ciTimer;
        private bool _ciConnected, _clRunning, _ciPipe, _statusBusy, _busyQuery, _rollInClass;
        private BridgeFail _ciFail;
        private int _drawSeq;
        private readonly HashSet<string> _used = new HashSet<string>();   // 本轮（这节课）已抽出的名字：上课抽签不放回
        private string _rosterSig = "";
        private bool _statusOk, _statusInClass;
        private string _statusSubject = "", _statusState = "";
        private int _statusLesson;

        private string _path = "";
        private string _source = "none";       // auto / file / text / none
        private List<RosterPerson> _roster = new List<RosterPerson>();
        private string _genderFilter = "";     // ""=全部 "男" "女"
        private int _count = 1;
        private int _phase;                    // 0=选人数 1=滚动 2=结果
        private DispatcherTimer _rollTimer;
        private double _cardH;
        private bool _closed;
        private int _sendSeq;
        private List<string> _result;
        private WindowDrag _drag;
        private static LotteryWindow _open;

        private LotteryWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;   // 位置统一在 FitWindow 里按工作区居中
            Title = "ClassIsPen 随机选人";

            _card = new Border
            {
                Width = W,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(20),
                Background = new LinearGradientBrush(
                    Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xF8, 0xF9, 0xFC),
                    new Point(0.5, 0), new Point(0.5, 1)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x1C, 0x00, 0x00, 0x00)),
                BorderThickness = new Thickness(1),
            };
            var body = new StackPanel { Margin = new Thickness(24, 18, 24, 18) };

            // ---- 标题 ----
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            // 标题图标用软件自己的图标（app256.png），不再用"抽"字圆圈
            head.Children.Add(DialogClose.Icon(34));
            head.Children.Add(new TextBlock
            {
                Text = "随机选人",
                FontFamily = UiFont,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x2A, 0x34)),
            });
            // 右上角 × 随时关闭（滚动中也能关；关闭后后台的查询/发送回执会自动作废）
            body.Children.Add(DialogClose.WithHeader(head, Close));

            // ---- 名单行：左说明（可换行），右「导入名单 ▾」 ----
            var rosterRow = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            rosterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rosterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _rosterTxt = new TextBlock
            {
                Text = "",
                FontFamily = UiFont,
                FontSize = 12,
                LineHeight = 18.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(CSub),
                VerticalAlignment = VerticalAlignment.Center,
            };
            rosterRow.Children.Add(_rosterTxt);

            var importTb = new TextBlock
            {
                Text = "导入名单 ▾",
                FontFamily = UiFont,
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = new SolidColorBrush(CBlue),
                VerticalAlignment = VerticalAlignment.Center,
            };
            _importBtn = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xF5, 0xFF)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(11, 7, 11, 7),
                Margin = new Thickness(10, 0, 0, 0),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Child = importTb,
            };
            _importBtn.MouseEnter += (s, e) => _importBtn.Opacity = 0.85;
            _importBtn.MouseLeave += (s, e) => _importBtn.Opacity = 1;
            _importBtn.MouseLeftButtonDown += (s, e) => e.Handled = true;
            _importBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; OpenImportSource(); };
            Grid.SetColumn(_importBtn, 1);
            rosterRow.Children.Add(_importBtn);
            body.Children.Add(rosterRow);

            // ---- 人数选择区（滚动/结果时收起）----
            _pickPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            _pickPanel.Children.Add(new TextBlock
            {
                Text = "抽取人数",
                FontFamily = UiFont,
                FontSize = 12.2,
                Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x6A, 0x73)),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            var countRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 0),
            };
            _minusBtn = RoundBtn("−", () => StepCount(-1));
            _countTxt = new TextBlock
            {
                Text = "1",
                FontFamily = NumFont,
                FontSize = 54,
                FontWeight = FontWeights.Light,
                Foreground = new SolidColorBrush(CInk),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                MinWidth = 104,
            };
            _plusBtn = RoundBtn("＋", () => StepCount(1));
            countRow.Children.Add(_minusBtn);
            countRow.Children.Add(_countTxt);
            countRow.Children.Add(_plusBtn);
            _pickPanel.Children.Add(countRow);

            // 性别筛选：名单带性别信息时才显示
            _genderRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 8, 0, 0),
                Visibility = Visibility.Collapsed,
            };
            _gAllBtn = MakeSeg(out _gAllTxt, () => SetGenderFilter(""));
            _gMaleBtn = MakeSeg(out _gMaleTxt, () => SetGenderFilter(LotteryRoster.GenderMale));
            _gFemBtn = MakeSeg(out _gFemTxt, () => SetGenderFilter(LotteryRoster.GenderFemale));
            _genderRow.Children.Add(_gAllBtn);
            _genderRow.Children.Add(_gMaleBtn);
            _genderRow.Children.Add(_gFemBtn);
            _pickPanel.Children.Add(_genderRow);
            body.Children.Add(_pickPanel);

            // ---- 滚动 / 结果大字区 ----
            _bigTxt = new TextBlock
            {
                Text = "",
                FontFamily = UiFont,
                FontSize = 42,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(CInk),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 52,
                Margin = new Thickness(0, 4, 0, 4),
            };
            _bigScroll = new ScrollViewer
            {
                Content = _bigTxt,
                MaxHeight = 214,
                Margin = new Thickness(0, 12, 0, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
                Visibility = Visibility.Collapsed,
            };
            body.Children.Add(_bigScroll);

            _hint = new TextBlock
            {
                Text = "",
                FontFamily = UiFont,
                FontSize = 12,
                LineHeight = 19,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 0),
                Foreground = new SolidColorBrush(CFaint),
            };
            body.Children.Add(_hint);

            _sendHint = new TextBlock
            {
                Text = "",
                FontFamily = UiFont,
                FontSize = 12,
                LineHeight = 19,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0),
                Foreground = new SolidColorBrush(CFaint),
                Visibility = Visibility.Collapsed,
            };
            body.Children.Add(_sendHint);

            // ---- 按钮行：左（取消/再抽一次） 右（开始抽取/完成） ----
            var btns = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _leftBtn = MakeButton("取消", false, out _leftTxt);
            _leftBtn.HorizontalAlignment = HorizontalAlignment.Left;
            _leftBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; OnLeft(); };
            btns.Children.Add(_leftBtn);

            _goBtn = MakeButton("开始抽取", true, out _goTxt);
            _goBtn.HorizontalAlignment = HorizontalAlignment.Right;
            _goBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; OnGo(); };
            Grid.SetColumn(_goBtn, 1);
            btns.Children.Add(_goBtn);
            body.Children.Add(btns);

            // ---- 当前课程 / 已抽·未抽人数 / 重置名单 ----
            var roundRow = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            roundRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            roundRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _roundTxt = new TextBlock
            {
                Text = "当前：— · 已抽 0 人 / 未抽 0 人",
                FontFamily = UiFont,
                FontSize = 11.8,
                LineHeight = 18,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(CSub),
                VerticalAlignment = VerticalAlignment.Center,
            };
            roundRow.Children.Add(_roundTxt);
            var resetTb = new TextBlock
            {
                Text = "重置名单",
                FontFamily = UiFont,
                FontSize = 11.6,
                FontWeight = FontWeights.Medium,
                Foreground = new SolidColorBrush(CBlue),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _resetBtn = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xF5, 0xFF)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(8, 0, 0, 0),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Child = resetTb,
            };
            _resetBtn.MouseEnter += (s, e) => _resetBtn.Background = new SolidColorBrush(Color.FromRgb(0xE0, 0xEE, 0xFF));
            _resetBtn.MouseLeave += (s, e) => _resetBtn.Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xF5, 0xFF));
            _resetBtn.MouseLeftButtonDown += (s, e) => e.Handled = true;
            _resetBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; ResetRoundByUser(); };
            Grid.SetColumn(_resetBtn, 1);
            roundRow.Children.Add(_resetBtn);
            body.Children.Add(roundRow);

            // ---- ClassIsland 异常提示（只在未连接 / 插件异常时出现；已连接时由"当前课程/放学后"那行体现，不重复显示）----
            _ciRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 0),
                Visibility = Visibility.Collapsed,
            };
            _ciDot = new System.Windows.Shapes.Ellipse
            {
                Width = 7, Height = 7,
                Fill = new SolidColorBrush(Color.FromRgb(0xB9, 0xC0, 0xCC)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            };
            _ciTxt = new TextBlock
            {
                Text = "ClassIsland · 检查连接中…",
                FontFamily = UiFont,
                FontSize = 11.6,
                Foreground = new SolidColorBrush(CFaint),
                VerticalAlignment = VerticalAlignment.Center,
            };
            _ciRow.Children.Add(_ciDot);
            _ciRow.Children.Add(_ciTxt);
            body.Children.Add(_ciRow);

            _card.Child = body;
            Content = new Grid { Children = { _card } };
            _drag = new WindowDrag(this, _card);    // 按住卡片空白/文字处就能拖走这个小窗
            FitWindow();          // 先按当前内容定好窗口大小（不等 Loaded 那一下闪）

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; Close(); }
                else if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    if (_phase == 0) OnGo();
                    else if (_phase == 2) Close();
                }
            };

            Loaded += (s, e) =>
            {
                try { Native.KillTouchUI(this); } catch { }
                try { TouchBridge.Attach(this); } catch { }
                try { PointerRouter.Attach(this, true, () => { try { _drag.MarkMoved(); } catch { } }); } catch { }
                try
                {
                    Glow.Apply(this, 22, 20);
                    Opacity = 0;                 // 先透明：等排版/补量稳定后再淡入（避免打开时跳一下）
                    Activate();
                }
                catch { }
                InitRoster();
                UpdateRoundUi();
                PollStatus();
                _ciTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2000) };
                _ciTimer.Tick += (s2, e2) => PollStatus();
                _ciTimer.Start();

                // 首次加载后补量几拍：Loaded 那一刻部分文本还没完成排版，只 Fit 一次会算矮几像素
                // （底部常驻状态被裁掉、点一下才正常）。这里自动补量，不用用户点。
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (!_closed) FitWindow(); }));
                foreach (int ms in new[] { 60, 180, 420 })
                {
                    var rt = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                    rt.Tick += (s2, e2) => { try { rt.Stop(); } catch { } if (!_closed) FitWindow(); };
                    rt.Start();
                }
                // 首帧先透明：等排版稳定 + 首次重算完，再居中淡入（多个二级窗同时开着时打开不再"打一下"）
                var fade = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
                fade.Tick += (s2, e2) =>
                {
                    try { fade.Stop(); } catch { }
                    if (_closed) return;
                    FitWindow();
                    try
                    {
                        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
                        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                    }
                    catch { }
                };
                fade.Start();
            };
            Closed += (s, e) =>
            {
                _closed = true;
                try { _rollTimer?.Stop(); } catch { }
                try { _ciTimer?.Stop(); } catch { }
            };
            TopStack.Register(this);        // 所有二级浮窗统一排 Z 序：谁最后被点/拖谁在上，不再互相抢置顶
        }

        // ---------------- 名单来源 ----------------

        private void InitRoster()
        {
            _count = Math.Max(1, LotteryRoster.SavedCount);
            _genderFilter = "";
            ReloadRoster(true);
            _phase = 0;
            ApplyPhase();
        }

        /// <summary>重新读取当前名单（粘贴保存的原文优先，其次文件），并刷新来源说明与人数上限。</summary>
        private void ReloadRoster(bool fixCount)
        {
            string err = null;
            string custom = LotteryRoster.SavedText;
            List<RosterPerson> list;

            if (custom.Trim().Length > 0)
            {
                _source = "text";
                _path = "";
                list = LotteryRoster.Parse(custom, out err);
            }
            else if (LotteryRoster.Cleared)
            {
                // 用户点了「删除全部名单」：真的为空，不再自动找回 birthdays.json
                _source = "none";
                _path = "";
                _roster = new List<RosterPerson>();
                _rosterSig = "";
                _used.Clear();
                _rosterTxt.Text = "名单已清空：点右边「导入名单」重新导入自己的名单（或选自动查找 ClassIsland）";
                _rosterTxt.Foreground = new SolidColorBrush(CRed);
                UpdateGenderUi();
                UpdateRoundUi();
                return;
            }
            else
            {
                _path = LotteryRoster.ResolvePath();
                if (string.IsNullOrEmpty(_path))
                {
                    _source = "none";
                    _roster = new List<RosterPerson>();
                    _rosterTxt.Text = "还没找到名单：点右边「导入名单」，可自动查找 ClassIsland、选文件或粘贴名单";
                    _rosterTxt.Foreground = new SolidColorBrush(CRed);
                    UpdateGenderUi();
                    UpdateRoundUi();
                    return;
                }
                _source = LotteryRoster.SavedPath.Length > 0 ? "file" : "auto";
                list = LotteryRoster.Load(_path, out err);
            }

            string newSig = "";
            if (list != null) for (int i = 0; i < list.Count; i++) newSig += list[i].Name + "\n";
            if (_rosterSig.Length > 0 && newSig != _rosterSig) _used.Clear();     // 名单换了 → 本轮剩余重置
            _rosterSig = newSig;
            _roster = list ?? new List<RosterPerson>();
            if (_roster.Count > 0)
            {
                int m = 0, f = 0;
                foreach (var p in _roster)
                {
                    if (p.Gender == LotteryRoster.GenderMale) m++;
                    else if (p.Gender == LotteryRoster.GenderFemale) f++;
                }
                string t = "名单：" + _roster.Count + " 人";
                if (m + f > 0)
                    t += "（男 " + m + " · 女 " + f + (m + f < _roster.Count ? " · 未标 " + (_roster.Count - m - f) : "") + "）";
                string src;
                if (_source == "text")
                {
                    string lbl = LotteryRoster.SavedLabel;
                    src = lbl.Length > 0 ? "已保存名单（" + lbl + "）" : "自定义名单（粘贴）";
                }
                else if (_source == "file") src = Path.GetFileName(_path);
                else src = "自动查找 · " + Path.GetFileName(_path);
                t += "\n来源：" + src;
                _rosterTxt.Text = t;
                _rosterTxt.Foreground = new SolidColorBrush(CSub);
            }
            else
            {
                _rosterTxt.Text = "这份名单读不出姓名：" + (err ?? "格式不对") + "，换个文件或重新导入";
                _rosterTxt.Foreground = new SolidColorBrush(CRed);
            }

            UpdateGenderUi();
            if (fixCount)
            {
                var pool = Pool();
                int max = Math.Max(1, pool.Count);
                if (_count < 1) _count = 1;
                if (_count > max) _count = max;
            }
            _countTxt.Text = _count.ToString();
            UpdateRoundUi();
        }

        /// <summary>
        /// 当前可抽候选池：上课中 = 本轮剩余名单（!_used）∩ 性别筛选；非上课/状态未知 = 全班 ∩ 性别筛选。
        /// </summary>
        private List<RosterPerson> Pool()
        {
            IList<RosterPerson> src = _roster;
            if (_statusOk && _statusInClass)
            {
                var rem = new List<RosterPerson>(_roster.Count);
                foreach (var p in _roster) if (!_used.Contains(p.Name)) rem.Add(p);
                src = rem;
            }
            return LotteryRoster.Filter(src, _genderFilter);
        }

        private int CountUsed()
        {
            int n = 0;
            foreach (var p in _roster) if (_used.Contains(p.Name)) n++;
            return n;
        }

        private void UpdateGenderUi()
        {
            int m = 0, f = 0;
            foreach (var p in _roster)
            {
                if (p.Gender == LotteryRoster.GenderMale) m++;
                else if (p.Gender == LotteryRoster.GenderFemale) f++;
            }
            bool hasGender = m + f > 0;
            _genderRow.Visibility = hasGender ? Visibility.Visible : Visibility.Collapsed;
            if (!hasGender) _genderFilter = "";
            if (_genderFilter == LotteryRoster.GenderMale && m == 0) _genderFilter = "";
            if (_genderFilter == LotteryRoster.GenderFemale && f == 0) _genderFilter = "";

            _gAllTxt.Text = "全部 " + _roster.Count;
            _gMaleTxt.Text = "男生 " + m;
            _gFemTxt.Text = "女生 " + f;
            StyleSeg(_gAllBtn, _gAllTxt, _genderFilter == "");
            StyleSeg(_gMaleBtn, _gMaleTxt, _genderFilter == LotteryRoster.GenderMale);
            StyleSeg(_gFemBtn, _gFemTxt, _genderFilter == LotteryRoster.GenderFemale);
        }

        private void SetGenderFilter(string g)
        {
            if (_phase != 0) return;
            if (_genderFilter == g) return;
            _genderFilter = g;
            UpdateGenderUi();
            var pool = Pool();
            int max = Math.Max(1, pool.Count);
            if (_count > max) _count = max;
            _countTxt.Text = _count.ToString();
            SetPickHint();
            FitWindow();
        }

        // ---------------- 三种导入方式 ----------------

        /// <summary>
        /// 「导入名单 ▾」→ 弹「导入名单」选择小窗（三种方式 + 文件类型/要求说明）。
        /// 以前用的 Popup 菜单第一次弹会错位、还要补点一下，改成独立模态小窗后不会再错位。
        /// </summary>
        private void OpenImportSource()
        {
            if (_phase == 1) return;
            int pick = LotterySourceWindow.Show(this);
            if (pick == 0) UseAutoSource();
            else if (pick == 1) PickFile();
            else if (pick == 2) PasteRoster();
            else if (pick == 3) EditSavedRoster();
            else if (pick == 4) DeleteSavedRoster();
        }

        /// <summary>方式 1：自动查找（清掉保存的名单内容和清空标记，重新扫描 ClassIsland 常见目录）。</summary>
        private void UseAutoSource()
        {
            if (_phase == 1) return;
            LotteryRoster.UseAuto();
            ResetToListChange();
        }

        /// <summary>方式 2：从文件导入（记路径；支持 JSON 生日名单和 txt/csv 文本名单）。</summary>
        private void PickFile()
        {
            if (_phase == 1) return;
            var dlg = new OpenFileDialog
            {
                Title = "导入名单（.xlsx 要求表头含「姓名」列，可带「性别」列；也支持 .json / .txt / .csv）",
                Filter = "名单文件 (*.xlsx;*.json;*.txt;*.csv)|*.xlsx;*.json;*.txt;*.csv|Excel 工作簿 (*.xlsx)|*.xlsx|生日名单 (birthdays.json)|birthdays.json|文本 / CSV (*.txt;*.csv)|*.txt;*.csv|所有文件 (*.*)|*.*",
                CheckFileExists = true,
            };
            if (dlg.ShowDialog(this) != true) return;
            string path = dlg.FileName;

            var list = LotteryRoster.Load(path, out string err);
            if (list.Count == 0)
            {
                SetHint(err ?? "这个文件里没有可用的姓名", CRed);
                FitWindow();
                return;
            }
            // 导入完就把名单内容快照写进程序（注册表），源文件之后删了/移走都不影响；
            // 想改内容用「导入名单 → 编辑名单内容…」，想清空用「删除全部名单」。
            LotteryRoster.SaveSnapshot(list, Path.GetFileName(path));
            ResetToListChange();
        }

        /// <summary>方式 3：粘贴名单（可带性别；原文存注册表，下次直接用）。</summary>
        private void PasteRoster()
        {
            if (_phase == 1) return;
            string txt;
            if (!LotteryImportWindow.Show(this, LotteryRoster.SavedText, out txt)) return;
            var list = LotteryRoster.Parse(txt, out string err);
            if (list.Count == 0)
            {
                SetHint(string.IsNullOrEmpty(err) ? "名单里没有可用的姓名" : err, CRed);
                FitWindow();
                return;
            }
            LotteryRoster.SaveSnapshot(list, "粘贴");
            ResetToListChange();
        }

        /// <summary>方式 4：编辑已保存的名单内容（没保存过就按当前名单生成文本）；保存后同样是快照，不再依赖源文件。</summary>
        private void EditSavedRoster()
        {
            if (_phase == 1) return;
            string prefill = LotteryRoster.SavedText;
            if (prefill.Trim().Length == 0 && _roster.Count > 0)
                prefill = LotteryRoster.Format(_roster);
            string txt;
            if (!LotteryImportWindow.Show(this, prefill, out txt, "编辑名单", "ClassIsPen 编辑名单", "保存")) return;
            var list = LotteryRoster.Parse(txt, out string err);
            if (list.Count == 0)
            {
                SetHint(string.IsNullOrEmpty(err) ? "名单里没有可用的姓名" : err, CRed);
                FitWindow();
                return;
            }
            string label = LotteryRoster.SavedLabel;
            if (label.Length == 0) label = "手动编辑";
            LotteryRoster.SaveSnapshot(list, label);
            ResetToListChange();
        }

        /// <summary>方式 5：删除全部名单（清空已保存内容，并置"已清空"标记，不自动找回 birthdays.json）。</summary>
        private void DeleteSavedRoster()
        {
            if (_phase == 1) return;
            if (_roster.Count == 0 && LotteryRoster.SavedText.Length == 0 && !LotteryRoster.Cleared) return;
            bool go = MessageWindow.Confirm(
                "删除全部名单",
                "会把程序里保存的名单内容全部清空（已导入 / 粘贴 / 正在使用的这份）。\n" +
                "清空后不会再显示名单，也不会自动找回 ClassIsland 的名单，需要重新导入才能抽人。",
                "删除全部", true, "取消");
            if (!go) return;
            LotteryRoster.ClearAll();
            ResetToListChange();
            SetHint("名单已清空：点「导入名单」可重新导入自己的名单", CFaint);
            FitWindow();
        }

        /// <summary>名单换了：回到选人数阶段、清掉上次结果、重新读男女数量。</summary>
        private void ResetToListChange()
        {
            _phase = 0;
            _result = null;
            _genderFilter = "";
            _sendHint.Text = "";
            _drawSeq++;                  // 作废还在路上的状态查询
            _busyQuery = false;
            _rollInClass = false;
            _used.Clear();               // 新名单：本轮剩余从全班重新开始
            try { _rollTimer?.Stop(); } catch { }
            ReloadRoster(true);
            ApplyPhase();
        }

        // ---------------- 人数 ----------------

        private void StepCount(int d)
        {
            if (_phase != 0) return;
            var pool = Pool();
            int max = Math.Max(1, pool.Count);
            _count = Math.Max(1, Math.Min(max, _count + d));
            _countTxt.Text = _count.ToString();
            if (_roster.Count == 0)
            {
                SetHint(LotteryRoster.Cleared
                    ? "名单已清空：点右上角「导入名单」重新导入自己的名单"
                    : "还没找到名单：点右上角「导入名单」选一份名单", CRed);
            }
            else if (pool.Count > 0 && _count == max && d > 0)
            {
                bool inClass = _statusOk && _statusInClass;
                SetHint("已经到上限啦：" + (string.IsNullOrEmpty(_genderFilter) ? (inClass ? "本轮剩余一共 " : "名单一共 ") : _genderFilter + "生一共 ") + pool.Count + " 人", CFaint);
            }
            else
            {
                SetPickHint();
            }
            FitWindow();
        }

        private void SetPickHint()
        {
            if (_roster.Count == 0)
            {
                SetHint(LotteryRoster.Cleared
                    ? "名单已清空：点右上角「导入名单」重新导入自己的名单"
                    : "还没找到名单：点右上角「导入名单」自动查找、选文件或粘贴名单", CRed);
                return;
            }
            bool inClass = _statusOk && _statusInClass;
            var pool = Pool();
            if (pool.Count == 0)
            {
                if (inClass)
                    SetHint("本轮剩余名单已经抽完（已抽 " + CountUsed() + " / " + _roster.Count + " 人）：点「重置名单」重新开始，或等下一节课", CFaint);
                else
                    SetHint("当前筛选（" + _genderFilter + "生）没有可抽的人，换成「全部」或导入带性别标注的名单", CRed);
                return;
            }
            if (inClass)
            {
                string g = string.IsNullOrEmpty(_genderFilter) ? "" : _genderFilter + "生 ";
                SetHint("上课中：从本轮剩余名单抽（" + g + pool.Count + " 人可选，抽中即移出、不放回）", CFaint);
            }
            else if (string.IsNullOrEmpty(_genderFilter))
                SetHint("当前未上课/未连接：从全班名单抽（放回、不计次数）", CFaint);
            else
                SetHint("从" + _genderFilter + "生里随机抽（" + pool.Count + " 人可选；未上课时放回、不计次数）", CFaint);
        }

        private void SetHint(string text, Color color)
        {
            _hint.Text = text;
            _hint.Foreground = new SolidColorBrush(color);
        }

        // ---------------- 阶段 ----------------

        private void ApplyPhase()
        {
            bool pick = _phase == 0;
            _pickPanel.Visibility = pick ? Visibility.Visible : Visibility.Collapsed;
            _bigScroll.Visibility = pick ? Visibility.Collapsed : Visibility.Visible;
            _sendHint.Visibility = _phase == 2 ? Visibility.Visible : Visibility.Collapsed;

            _leftTxt.Text = pick ? "取消" : "再抽一次";
            _goTxt.Text = pick ? (_roster.Count == 0 ? "导入名单…" : "开始抽取") : "完成";

            bool rolling = _phase == 1 || _busyQuery;
            _leftBtn.Opacity = rolling ? 0.45 : 1;
            _goBtn.Opacity = rolling ? 0.45 : 1;
            _countTxt.Text = _count.ToString();

            if (pick)
            {
                _bigTxt.Text = "";
                _sendHint.Text = "";
                UpdateGenderUi();
                var pool = Pool();
                int max = Math.Max(1, pool.Count);
                if (_count > max) _count = max;
                if (_count < 1) _count = 1;
                _countTxt.Text = _count.ToString();
                SetPickHint();
            }
            UpdateRoundUi();
            FitWindow();
        }

        private void OnLeft()
        {
            if (_busyQuery) return;
            if (_phase == 0) { Close(); return; }
            if (_phase == 1) return;
            BeginRoll();        // 再抽一次
        }

        private void OnGo()
        {
            if (_phase == 1 || _busyQuery) return;
            if (_phase == 2) { Close(); return; }
            if (_roster.Count == 0) { OpenImportSource(); return; }
            BeginRoll();
        }

        /// <summary>
        /// 「开始抽取 / 再抽一次」：每次抽之前先查一次 ClassIsland status（isClass / lessonIndex / subject），
        /// 查完按规则决定从「本轮剩余名单」还是「全班名单」抽，再开始滚动。
        /// </summary>
        private void BeginRoll()
        {
            if (_phase == 1 || _busyQuery) return;
            ReloadRoster(true);                 // 名单可能刚被重新导入，开抽前再读一遍
            if (_roster.Count == 0) { _phase = 0; ApplyPhase(); return; }

            _busyQuery = true;
            int seq = ++_drawSeq;
            _leftBtn.Opacity = 0.45;
            _goBtn.Opacity = 0.45;
            UpdateRoundUi();
            SetHint("正在查询 ClassIsland 上课状态…", CFaint);
            Task.Run(() =>
            {
                ClassIslandState st = null;
                bool pipe = false;
                try
                {
                    // 管道不在（ClassIsland 没开/没装插件）就别等连接超时，直接按未连接处理
                    pipe = ClassIslandBridge.IsAvailable();
                    if (pipe) st = ClassIslandBridge.QueryStatus(800);
                }
                catch { }
                if (st == null) st = new ClassIslandState { Fail = pipe ? BridgeFail.Error : BridgeFail.NoPipe, PipeExists = pipe };
                bool clRun = st.Ok || pipe;
                if (!clRun) { try { clRun = Program.ClassIslandRunning(); } catch { } }
                try
                {
                    Dispatcher.BeginInvoke(new Action(() => OnStatusBeforeDraw(seq, st, clRun, pipe)));
                }
                catch { }
            });
        }

        /// <summary>status 查回来了：更新本轮剩余与课程提示，算出候选池，开始滚动。</summary>
        private void OnStatusBeforeDraw(int seq, ClassIslandState st, bool clRunning = false, bool pipeExists = false)
        {
            if (_closed || seq != _drawSeq) return;
            _busyQuery = false;
            bool ok = st != null && st.Ok;
            BridgeFail fail = ok ? BridgeFail.None : (st != null ? st.Fail : BridgeFail.Error);
            if (st != null && st.PipeExists) pipeExists = true;
            SetCiStatus(ok, clRunning, pipeExists, fail);
            ApplyStatusState(st);
            bool inClass = ok && st.IsClass;

            var pool = Pool();
            if (pool.Count == 0)
            {
                _phase = 0;
                ApplyPhase();
                if (_roster.Count == 0) return;
                if (inClass)
                    SetHint("本轮剩余名单已经抽完（已抽 " + CountUsed() + " / " + _roster.Count + " 人）：点「重置名单」重新开始，或等下一节课", CFaint);
                else if (_genderFilter.Length > 0)
                    SetHint("当前筛选（" + _genderFilter + "生）没有可抽的人了，换成「全部」或重置名单", CRed);
                FitWindow();
                return;
            }
            if (_count > pool.Count) _count = pool.Count;
            if (_count < 1) _count = 1;
            _countTxt.Text = _count.ToString();
            StartRoll(pool, inClass);
        }

        private void StartRoll(List<RosterPerson> pool, bool inClass)
        {
            if (_closed) return;
            if (_count < 1) _count = 1;
            if (_count > pool.Count) _count = pool.Count;
            LotteryRoster.SavedCount = _count;
            _rollInClass = inClass;

            _phase = 1;
            _busyQuery = false;
            ApplyPhase();
            SetHint("抽取中…", CFaint);
            _bigTxt.Text = pool[RandomNumberGenerator.GetInt32(pool.Count)].Name;
            _bigTxt.FontSize = 44;
            _bigTxt.LineHeight = 56;
            _bigTxt.Foreground = new SolidColorBrush(CInk);
            FitWindow();

            try { _rollTimer?.Stop(); } catch { }
            _rollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(55) };
            int ticks = 0;
            const int total = 13;       // ≈ 0.72 秒
            _rollTimer.Tick += (s, e) =>
            {
                ticks++;
                if (ticks < total)
                {
                    _bigTxt.Text = pool[RandomNumberGenerator.GetInt32(pool.Count)].Name;
                    return;
                }
                _rollTimer.Stop();
                FinishRoll(pool);
            };
            _rollTimer.Start();
        }

        private void FinishRoll(List<RosterPerson> pool)
        {
            _result = LotteryRoster.DrawNames(pool, _count);
            if (_rollInClass)
            {
                // 上课中：抽中即移出本轮剩余（不放回），下面「已抽/未抽」随之更新
                foreach (var n in _result) _used.Add(n);
                UpdateRoundUi();
            }
            string joined = string.Join("、", _result);
            string scope = _genderFilter.Length > 0 ? _genderFilter + "生 · " : "";
            _phase = 2;

            SetHint(scope + _result.Count + " 人已抽出", CFaint);

            _bigTxt.Text = joined;
            _bigTxt.FontSize = _result.Count <= 1 ? 46 : _result.Count <= 3 ? 34 : _result.Count <= 6 ? 26 : 21;
            _bigTxt.LineHeight = _bigTxt.FontSize * 1.28;
            _bigTxt.Foreground = new SolidColorBrush(CInk);

            // 抽到人的同一刻就把结果发给 ClassIsland：纯文本整行当横幅 ——「随机抽取n人：xxx，xxx，xxx」
            // 管道不在就不去等连接超时，直接算没发出去，本窗照常显示。
            string notice = "随机抽取" + _result.Count + "人：" + string.Join("，", _result);
            _sendHint.Text = "正在发送到 ClassIsland…";
            _sendHint.Foreground = new SolidColorBrush(CFaint);
            ApplyPhase();
            FitWindow();

            int seq = ++_sendSeq;      // 上一次抽取还没回执就作废，别把旧结果写到新的结果页上
            Task.Run(() =>
            {
                bool sent = false;
                BridgeFail fail = BridgeFail.None;
                try { sent = ClassIslandBridge.NotifyText(notice, out fail); } catch { }
                bool pipe = false;
                try { pipe = ClassIslandBridge.PipeExists(); } catch { }
                bool clRun = sent || pipe;
                if (!clRun) { try { clRun = Program.ClassIslandRunning(); } catch { } }
                try
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_closed || _phase != 2 || seq != _sendSeq) return;
                        SetCiStatus(sent, clRun, pipe, fail);
                        _sendHint.Text = sent
                            ? "已发送到 ClassIsland 展示"
                            : "结果已在本机显示";
                        _sendHint.Foreground = new SolidColorBrush(sent ? CGreen : CFaint);
                        FitWindow();
                    }));
                }
                catch { }
            });
        }

        // ---------------- ClassIsland 连接状态 ----------------

        /// <summary>
        /// 每 2 秒查一次 ClassIsland 上课状态：刷新底部「当前课程 + 已抽/未抽」和连接状态；
        /// 查到换节 / 下课 / 放学就把「本轮剩余名单」重置为全班（上课中抽签规则）。
        /// </summary>
        private void PollStatus()
        {
            if (_statusBusy || _closed || _phase == 1 || _busyQuery) return;
            _statusBusy = true;
            Task.Run(() =>
            {
                ClassIslandState st = null;
                bool pipe = false;
                try
                {
                    pipe = ClassIslandBridge.IsAvailable();
                    if (pipe) st = ClassIslandBridge.QueryStatus(500);
                }
                catch { }
                if (st == null) st = new ClassIslandState { Fail = pipe ? BridgeFail.Error : BridgeFail.NoPipe, PipeExists = pipe };
                bool clRun = st.Ok || pipe;
                if (!clRun) { try { clRun = Program.ClassIslandRunning(); } catch { } }
                try
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _statusBusy = false;
                        if (_closed) return;
                        if (_busyQuery || _phase == 1) return;      // 正在抽签查询/滚动：别用旧轮询结果插队
                        bool ok = st.Ok;
                        SetCiStatus(ok, clRun, pipe, ok ? BridgeFail.None : st.Fail);
                        if (ok) ApplyStatusState(st);
                        else
                        {
                            _statusOk = false;
                            UpdateRoundUi();
                        }
                    }));
                }
                catch { _statusBusy = false; }
            });
        }

        /// <summary>
        /// 套用一次 status 结果并维护「本轮剩余名单」（_used = 本轮已抽出的名字）：
        ///   · isClass == false（下课/放学期间）：重置本轮剩余为全班（抽签时放回、不删、不计次数）；
        ///   · isClass == true：若上一次不是上课，或换节了（lessonIndex 或 subject 变了）→ 重置本轮剩余为全班。
        /// </summary>
        private void ApplyStatusState(ClassIslandState st)
        {
            if (st == null || !st.Ok)
            {
                bool was = _statusOk;
                _statusOk = false;
                UpdateRoundUi();
                if (was && _phase == 0) { SetPickHint(); FitWindow(); }
                return;
            }
            bool prevKnown = _statusOk, prevInClass = _statusInClass;
            bool inClass = st.IsClass;
            bool changed = false;
            if (!inClass)
            {
                if (_used.Count > 0) { _used.Clear(); changed = true; }
            }
            else
            {
                bool lessonChanged = _statusOk && (!_statusInClass
                    || st.LessonIndex != _statusLesson
                    || !string.Equals(st.Subject ?? "", _statusSubject ?? "", StringComparison.Ordinal));
                if (lessonChanged && _used.Count > 0) { _used.Clear(); changed = true; }
            }
            _statusOk = true;
            _statusInClass = inClass;
            _statusSubject = st.Subject ?? "";
            _statusState = st.State ?? "";
            _statusLesson = st.LessonIndex;
            UpdateRoundUi();
            // 状态从"未知/非上课"变成"上课"（或换节重置）时，选人数页的提示也要换（上课中/放回说明）
            if (changed || !prevKnown || prevInClass != inClass)
            {
                if (_phase == 0) SetPickHint();
                FitWindow();
            }
        }

        private void ResetRoundByUser()
        {
            if (_phase == 1 || _busyQuery) return;
            if (_roster.Count == 0) return;
            _used.Clear();
            UpdateRoundUi();
            if (_phase == 0)
            {
                var pool = Pool();
                int max = Math.Max(1, pool.Count);
                if (_count > max) _count = max;
                _countTxt.Text = _count.ToString();
                SetHint("本轮名单已重置：可抽 " + pool.Count + " 人（全班 " + _roster.Count + " 人）", CFaint);
                FitWindow();
            }
        }

        private static string StateLabel(string state)
        {
            switch (state)
            {
                case "Breaking": return "课间";
                case "PrepareOnClass": return "预备";
                case "AfterSchool": return "放学后";
                default: return "未上课";
            }
        }

        /// <summary>底部常驻：当前课程 + 已抽取人数 / 未抽取人数。</summary>
        private void UpdateRoundUi()
        {
            if (_roundTxt == null || _resetBtn == null) return;
            if (_roster.Count == 0)
            {
                const string none = "当前：— · 已抽 0 人 / 未抽 0 人";
                if (_roundTxt.Text != none) _roundTxt.Text = none;
                _resetBtn.Opacity = 0.45;
                return;
            }
            string where;
            if (!_statusOk)
            {
                // 未连接 / 插件异常的具体原因由最下面那行状态说明负责，这里只显示占位，避免两行重复说同一件事
                where = "当前：—";
            }
            else if (_statusInClass) where = "当前课程：" + (string.IsNullOrEmpty(_statusSubject) ? "上课中" : _statusSubject);
            else where = "当前：" + StateLabel(_statusState);
            int used = CountUsed();
            string t = where + " · 已抽 " + used + " 人 / 未抽 " + (_roster.Count - used) + " 人";
            if (_roundTxt.Text != t) _roundTxt.Text = t;
            _resetBtn.Opacity = (_phase == 1 || _busyQuery) ? 0.45 : 1;
        }

        private void SetCiStatus(bool connected, bool clRunning = false, bool pipeExists = false, BridgeFail fail = BridgeFail.None)
        {
            _ciConnected = connected;
            _clRunning = clRunning;
            _ciPipe = pipeExists;
            _ciFail = fail;
            _ciDot.Fill = new SolidColorBrush(connected ? CGreen : Color.FromRgb(0xB9, 0xC0, 0xCC));
            string t = "";
            if (connected)
            {
                // 已连接不再单独显示一行"ClassIsland · 已连接"：上面的「当前课程：… / 当前：放学后…」已经说明连上了
            }
            else if (pipeExists)
            {
                if (fail == BridgeFail.OldPlugin) t = "ClassIsland 已运行 · 抽签插件是旧版，请更新";
                else if (fail == BridgeFail.AccessDenied || fail == BridgeFail.Closed)
                    t = "ClassIsland 已运行 · 抽签插件拒绝连接（请更新插件）";
                else t = "ClassIsland 已运行 · 抽签插件未响应（请更新插件）";
            }
            else if (clRunning) t = "ClassIsland 已运行 · 抽签提醒插件未连接";
            else t = "ClassIsland · 未连接，无法使用部分功能";
            _ciTxt.Text = t;
            _ciTxt.Foreground = new SolidColorBrush(connected ? CGreen : Color.FromRgb(0xA8, 0x6A, 0x1E));
            var wantVis = connected ? Visibility.Collapsed : Visibility.Visible;
            bool visChanged = _ciRow.Visibility != wantVis;
            _ciRow.Visibility = wantVis;
            UpdateRoundUi();
            if (visChanged) FitWindow();
        }

        // ---------------- 外观工具 ----------------

        /// <summary>
        /// 按当前内容重算卡片高度和窗口大小。
        /// 注意：先清掉上次写死的 Height 再 Measure —— 卡片带着旧 Height 去量，DesiredSize 只会返回旧高度，
        /// 结果文字换行/多一行时窗口却长不高，小字就被切掉了。
        /// </summary>
        private void FitWindow()
        {
            _card.Height = double.NaN;
            _card.Clip = null;
            _card.Measure(new Size(W, double.PositiveInfinity));
            double h = Math.Ceiling(Math.Max(176, _card.DesiredSize.Height));
            _card.Height = h;
            _card.Clip = new RectangleGeometry(new Rect(0, 0, W, h), 20, 20);
            _cardH = h;
            Width = W + 44;
            Height = h + 44;
            if (_drag == null || !_drag.Moved)       // 用户拖过就留在原处，不再拉回屏幕中央
            {
                try
                {
                    var wa = SystemParameters.WorkArea;
                    Left = wa.Left + Math.Max(0, (wa.Width - Width) / 2);
                    Top = wa.Top + Math.Max(0, (wa.Height - Height) / 2);
                }
                catch { }
            }
        }

        private Border MakeSeg(out TextBlock tb, Action act)
        {
            tb = new TextBlock
            {
                Text = "",
                FontFamily = UiFont,
                FontSize = 12.2,
                FontWeight = FontWeights.Medium,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var b = new Border
            {
                Height = 30,
                CornerRadius = new CornerRadius(15),
                Padding = new Thickness(13, 0, 13, 0),
                Margin = new Thickness(4, 0, 4, 0),
                Background = new SolidColorBrush(CSegBg),
                BorderBrush = new SolidColorBrush(CSegLine),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = tb,
            };
            b.MouseLeftButtonDown += (s, e) => e.Handled = true;
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; act(); };
            return b;
        }

        private static void StyleSeg(Border b, TextBlock tb, bool on)
        {
            if (on)
            {
                b.Background = new SolidColorBrush(CBlue);
                b.BorderBrush = new SolidColorBrush(CBlue);
                tb.Foreground = Brushes.White;
            }
            else
            {
                b.Background = new SolidColorBrush(CSegBg);
                b.BorderBrush = new SolidColorBrush(CSegLine);
                tb.Foreground = new SolidColorBrush(CSub);
            }
        }

        private static Border RoundBtn(string glyph, Action act)
        {
            var b = new Border
            {
                Width = 40, Height = 40,
                CornerRadius = new CornerRadius(20),
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xDE, 0xE0, 0xE3)),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = UiFont,
                    FontSize = 18,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x4E, 0x59, 0x69)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            b.MouseLeftButtonDown += (s, e) => e.Handled = true;
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; act(); };
            return b;
        }

        private static Border MakeButton(string text, bool primary, out TextBlock tb)
        {
            tb = new TextBlock
            {
                Text = text,
                FontFamily = UiFont,
                FontSize = 12.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = primary ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x4E, 0x59, 0x69)),
            };
            var b = new Border
            {
                Height = 34,
                MinWidth = primary ? 96 : 72,
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(16, 0, 16, 0),
                Background = primary
                    ? new SolidColorBrush(CBlue)
                    : new SolidColorBrush(Color.FromRgb(0xEE, 0xF1, 0xF6)),
                Cursor = Cursors.Hand,
                Child = tb,
            };
            b.MouseEnter += (s, e) => b.Opacity = 0.86;
            b.MouseLeave += (s, e) => b.Opacity = 1;
            b.MouseLeftButtonDown += (s, e) => e.Handled = true;
            return b;
        }

        /// <summary>弹出随机选人小窗（模态，挂到工具条上；弹出期间每 300ms 抬顶，别被聚焦/计时器盖住）。</summary>
        public static void Show(Window owner)
        {
            // 已经开着就抬到最前（不重复开第二个）
            try
            {
                if (_open != null)
                {
                    if (_open.IsVisible)
                    {
                        Native.PumpTopmost(_open);
                        _open.Activate();
                        return;
                    }
                    _open = null;
                }
            }
            catch { _open = null; }

            var w = new LotteryWindow();
            _open = w;

            // 独立窗口：不设 Owner、不用 ShowDialog、也不登记 UiModal ——
            // 抽人窗开着时主界面仍然可拖动、可操作（以前设了 Owner 会把主界面禁用掉）。
            // Z 序交给 TopStack：不再自己每 300ms 抢置顶，多开二级窗也不会打架。
            w.Closed += (s, e) => { if (ReferenceEquals(_open, w)) _open = null; };
            Native.PumpTopmost(w);
            w.Show();
        }
    }
}
