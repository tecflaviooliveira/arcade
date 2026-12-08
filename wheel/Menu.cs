using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Path = System.IO.Path;
using ShapePath = System.Windows.Shapes.Path;

namespace VerticalArcade
{
    internal sealed class Menu : Window
    {
        private static readonly Color Paper = Rgb(250, 235, 218);
        private static readonly Color Breath = Rgb(192, 189, 196);
        private static readonly Color Ink = Rgb(8, 12, 20);
        private static readonly Color Orange = Rgb(255, 134, 89);
        private static readonly FontFamily Display = new FontFamily("Bahnschrift Condensed, Arial");
        private static readonly FontFamily Mono = new FontFamily("Consolas");
        private static readonly FontFamily Body = new FontFamily("Segoe UI");

        private readonly string root = AppDomain.CurrentDomain.BaseDirectory;
        private readonly string assets;
        private readonly bool forcePortrait;
        private readonly DispatcherTimer videoDelay, controllerTimer;
        private readonly Dictionary<string, BitmapSource> images = new Dictionary<string, BitmapSource>();
        private readonly Dictionary<int, Card> cards = new Dictionary<int, Card>();
        private readonly Stopwatch rotation = new Stopwatch();
        private List<Game> games = new List<Game>();

        private Canvas scene, deck;
        private Rectangle themePicture, themeTint, halo, previewOutline, cue;
        private Image previewPoster;
        private Grid preview;
        private MediaElement media;
        private TextBlock deckCount, collectionCount, metadata, title, subtitle, message, mediaStatus, playText, emptyPreview;
        private Button play;
        private bool portrait, fullscreen, starting = true;
        private string loadError, visibleTheme;
        private double width, height, wheelCenter, wheelPosition, wheelStart;
        private int target;
        private Process runningGame;
        private ushort previousPad;

        private Game Current { get { return games.Count == 0 ? null : games[Wrap(target)]; } }

        [STAThread]
        private static void Main(string[] args)
        {
            var application = new Application();
            application.Run(new Menu(Array.IndexOf(args, "--retrato") >= 0, Array.IndexOf(args, "--janela") >= 0));
        }

        private Menu(bool forcePortrait, bool windowed)
        {
            this.forcePortrait = forcePortrait;
            assets = Path.Combine(root, "wheel");
            Title = "Vertical Arcade";
            Background = Solid(Ink);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            MinWidth = 400;
            MinHeight = 300;
            var icon = Bitmap(Path.Combine(assets, "vertical.ico"), false);
            if (icon != null) Icon = icon;

            videoDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(240) };
            videoDelay.Tick += delegate { videoDelay.Stop(); StartPreview(); };
            controllerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(55) };
            controllerTimer.Tick += PollController;
            Loaded += async delegate
            {
                if (!windowed) PreferPortraitDisplay();
                SetFullscreen(!windowed);
                controllerTimer.Start();
                try { games = await Task.Run(() => new Catalog(root).Read()); }
                catch (Exception error) { loadError = error.Message; }
                starting = false;
                wheelPosition = target = 0;
                PopulateWheel();
                ShowGame();
            };
            SizeChanged += delegate { UpdateSceneLayout(); };
            PreviewKeyDown += HandleKey;
            MouseWheel += delegate(object sender, MouseWheelEventArgs e) { Move(e.Delta > 0 ? -1 : 1); e.Handled = true; };
            Closed += delegate
            {
                controllerTimer.Stop();
                videoDelay.Stop();
                ClosePreview();
                StopRotation();
            };
            SetWindowSize();
        }

        private void SetWindowSize()
        {
            var area = SystemParameters.WorkArea;
            bool tall = forcePortrait || area.Height > area.Width;
            Height = Math.Min(tall ? 960 : 810, area.Height * 0.94);
            Width = Math.Min(Height * (tall ? 9.0 / 16 : 16.0 / 9), area.Width * 0.94);
        }

        private void PreferPortraitDisplay()
        {
            foreach (Forms.Screen screen in Forms.Screen.AllScreens)
            {
                var bounds = screen.Bounds;
                if (bounds.Height <= bounds.Width) continue;
                const uint preserveSizeZOrderAndFocus = 0x0001 | 0x0004 | 0x0010;
                SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero,
                    bounds.Left + 25, bounds.Top + 25, 0, 0, preserveSizeZOrderAndFocus);
                break;
            }
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        private void SetFullscreen(bool value)
        {
            fullscreen = value;
            if (fullscreen)
            {
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                WindowState = WindowState.Maximized;
                Topmost = true;
            }
            else
            {
                WindowState = WindowState.Normal;
                ResizeMode = ResizeMode.CanResize;
                WindowStyle = WindowStyle.SingleBorderWindow;
                Topmost = false;
                SetWindowSize();
            }
            UpdateSceneLayout();
        }

        private void UpdateSceneLayout()
        {
            bool tall = forcePortrait || ActualHeight > ActualWidth * 1.13;
            if (scene != null && tall == portrait) return;
            portrait = tall;
            width = portrait ? 900 : 1440;
            height = portrait ? 1600 : 810;
            wheelCenter = portrait ? 782 : 402;
            StopRotation();
            wheelPosition = target;
            ClosePreview();
            Build();
            PopulateWheel();
            ShowGame();
        }

        private void Build()
        {
            scene = new Canvas { Width = width, Height = height, Background = Solid(Ink), ClipToBounds = true };
            Content = new Viewbox { Stretch = Stretch.Uniform, Child = scene };
            RenderOptions.SetBitmapScalingMode(scene, BitmapScalingMode.HighQuality);
            themePicture = Panel(scene, 0, 0, width, height, Solid(Ink));
            visibleTheme = null;
            Panel(scene, 0, 0, width, height, Wash(0, 0, 1, 0,
                Stop(Ink, portrait ? (byte)10 : (byte)6, 0), Stop(Ink, 30, 0.4), Stop(Ink, 230, 1)));
            Panel(scene, 0, 0, width, height, Wash(0, 0, 0, 1,
                Stop(Ink, 245, 0), Stop(Ink, 16, 0.17), Stop(Ink, 16, 0.48),
                Stop(Ink, 244, portrait ? 0.81 : 0.90), Stop(Ink, 255, 1)));
            themeTint = Panel(scene, 0, 0, width, height, null);
            DrawDial();

            double x = portrait ? 54 : 56;
            double headerY = portrait ? 54 : 40;
            DrawMark(scene, x, headerY, portrait ? 49 : 40);
            Put(scene, Text("VERTICAL", Display, portrait ? 43 : 35, Paper, FontWeights.Bold),
                x + (portrait ? 62 : 52), headerY - 9, 235, 54);
            Put(scene, Text("A R C A D E   /   M A M E   0.226", Mono, portrait ? 13 : 11, Breath),
                x + (portrait ? 65 : 55), headerY + (portrait ? 41 : 32), 275, 24);
            collectionCount = Text("", Mono, portrait ? 17 : 14, Breath);
            collectionCount.TextAlignment = TextAlignment.Right;
            Put(scene, collectionCount, width - x - 330, headerY + 15, 330, 26);
            Panel(scene, x, portrait ? 136 : 106, width - 2 * x, 1, Solid(Paper, 59));

            double px = portrait ? 54 : 551;
            double py = portrait ? 416 : 141;
            double pw = portrait ? 448 : 375;
            double ph = portrait ? 630 : 537;
            BuildPreview(px, py, pw, ph);

            double deckX = portrait ? px : 1081;
            double deckY = portrait ? py - 55 : 126;
            double deckRight = portrait ? px + pw : width - x;
            Put(scene, Text("J O G O S", Mono, portrait ? 20 : 15, Paper, FontWeights.Bold),
                deckX, deckY, 125, 32);
            deckCount = Text("", Mono, portrait ? 19 : 15, Breath);
            deckCount.TextAlignment = TextAlignment.Right;
            Put(scene, deckCount, deckRight - 125, deckY, 125, 32);
            Panel(scene, deckX, deckY + 35, deckRight - deckX, 1, Solid(Paper, 47));

            deck = new Canvas();
            double wheelTop = portrait ? 151 : deckY + 37;
            double wheelBottom = portrait ? 1485 : 724;
            deck.Clip = new RectangleGeometry(new Rect(0, wheelTop, width, wheelBottom - wheelTop));
            if (portrait)
                deck.OpacityMask = Wash(0, 0, 0, 1,
                    Stop(Colors.Black, 0, wheelTop / height), Stop(Colors.Black, 255, (wheelTop + 105) / height),
                    Stop(Colors.Black, 255, (wheelBottom - 85) / height), Stop(Colors.Black, 0, wheelBottom / height));
            Put(scene, deck, 0, 0, width, height);
            BuildDetails(x);
            BuildFooter(x);
        }

        private void DrawMark(Canvas parent, double x, double y, double size)
        {
            var mark = new Canvas { Width = 50, Height = 50, Background = Solid(Orange) };
            var arrows = new ShapePath
            {
                Data = Geometry.Parse("M 8,15 L 16,15 L 25,28 L 34,15 L 42,15 L 25,40 Z M 20,15 L 25,9 L 30,15 L 25,22 Z"),
                Fill = Solid(Ink),
            };
            mark.Children.Add(arrows);
            Put(parent, new Viewbox { Child = mark }, x, y, size, size);
        }

        private void DrawDial()
        {
            double radiusX = portrait ? 680 : 735;
            double radiusY = portrait ? 850 : 516;
            double edge = portrait ? 531 : 972;
            for (int index = 0; index < 4; index++)
            {
                double spread = index * 16;
                var ring = new Ellipse
                {
                    Stroke = Solid(Paper, (byte)(32 - index * 5)), StrokeThickness = index == 0 ? 2 : 1,
                    Fill = index == 0 ? Solid(Ink, 140) : null, IsHitTestVisible = false,
                };
                Put(scene, ring, edge - spread, wheelCenter - radiusY - spread, radiusX * 2 + spread * 2, radiusY * 2 + spread * 2);
            }
            halo = Panel(scene, edge - 47, wheelCenter - 375, 210, 750, null);
            cue = Panel(scene, portrait ? 529 : 960, wheelCenter - 15, 3, 30, Solid(Orange));
        }

        private void BuildPreview(double x, double y, double w, double h)
        {
            var frame = new Border
            {
                Background = Wash(0, 0, 1, 1, Stop(Rgb(43, 40, 45), 255, 0), Stop(Ink, 255, 0.55), Stop(Rgb(25, 28, 38), 255, 1)),
                BorderBrush = Solid(Paper, 75), BorderThickness = new Thickness(1.4), CornerRadius = new CornerRadius(14),
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 30, ShadowDepth = 11, Opacity = 0.67 },
            };
            Put(scene, frame, x, y, w, h);
            previewOutline = Panel(scene, x + 18, y - 1, w * 0.29, 3, Solid(Orange));
            var tag = Text("P R É V I A   D O   J O G O", Mono, portrait ? 15 : 13, Paper);
            Put(scene, tag, x + 22, y + 15, w - 124, 26);
            mediaStatus = Text("", Mono, portrait ? 14 : 12, Breath);
            mediaStatus.TextAlignment = TextAlignment.Right;
            Put(scene, mediaStatus, x + w - 120, y + 15, 98, 26);

            preview = new Grid { Background = Solid(Colors.Black), ClipToBounds = true };
            var bezel = new Border
            {
                BorderThickness = new Thickness(1), BorderBrush = Solid(Paper, 50),
                CornerRadius = new CornerRadius(5), Child = preview,
            };
            Put(scene, bezel, x + 14, y + 43, w - 28, h - 62);
            previewPoster = new Image { Stretch = Stretch.Uniform };
            preview.Children.Add(previewPoster);
            RenderOptions.SetBitmapScalingMode(previewPoster, BitmapScalingMode.NearestNeighbor);
            emptyPreview = Text("", Body, portrait ? 23 : 20, Breath);
            emptyPreview.TextAlignment = TextAlignment.Center;
            emptyPreview.TextWrapping = TextWrapping.Wrap;
            emptyPreview.HorizontalAlignment = HorizontalAlignment.Center;
            emptyPreview.VerticalAlignment = VerticalAlignment.Center;
            emptyPreview.Margin = new Thickness(34);
            preview.Children.Add(emptyPreview);
            for (int index = 0; index < 4; index++)
                Panel(scene, x + w - 43 + index * 6, y + h - 11, 3, 2, Solid(Paper, (byte)(44 + index * 13)));
        }

        private void BuildDetails(double x)
        {
            double y = portrait ? 1115 : 407;
            double max = portrait ? 796 : 460;
            Panel(scene, x, y - 16, portrait ? 112 : 67, 1, Solid(Paper, 110));
            metadata = Text("", Mono, portrait ? 20 : 15, Orange, FontWeights.Bold);
            Put(scene, metadata, x, y, max, 30);
            title = Text("", Display, portrait ? 96 : 75, Paper, FontWeights.Bold);
            title.FontStyle = FontStyles.Italic;
            title.Padding = new Thickness(0, 0, 13, 0);
            var titleFit = new Viewbox { Child = title, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left };
            Put(scene, titleFit, x - 3, y + (portrait ? 32 : 24), max, portrait ? 109 : 91);
            subtitle = Text("", Display, portrait ? 32 : 25, Paper, FontWeights.SemiBold);
            Put(scene, subtitle, x + 2, y + (portrait ? 148 : 106), max, 42);
            message = Text("", Body, portrait ? 17 : 13, Breath);
            message.TextWrapping = TextWrapping.Wrap;
            Put(scene, message, x + 2, y + (portrait ? 299 : 212), max, portrait ? 62 : 50);

            playText = Text("", Display, portrait ? 29 : 23, Ink, FontWeights.Bold);
            playText.TextAlignment = TextAlignment.Center;
            play = Action(playText);
            play.Click += delegate { Launch(); };
            Put(scene, play, x, y + (portrait ? 208 : 155), portrait ? 264 : 205, portrait ? 67 : 53);
        }

        private void BuildFooter(double x)
        {
            double y = portrait ? 1495 : 724;
            Panel(scene, x, y, width - 2 * x, 1, Solid(Paper, 68));
            Guide(x, y + 25, "↑  ↓", "Navegar");
            Guide(x + (portrait ? 225 : 191), y + 25, "ENTER", "Jogar");
            Guide(x + (portrait ? 448 : 387), y + 25, "ESC", "Sair");
            var toggle = Action(Text("F11   Tela cheia", Mono, portrait ? 16 : 14, Paper));
            toggle.Background = Solid(Paper, 10);
            toggle.BorderBrush = Solid(Paper, 64);
            toggle.BorderThickness = new Thickness(1);
            toggle.Click += delegate { SetFullscreen(!fullscreen); };
            AutomationProperties.SetName(toggle, "Alternar tela cheia");
            Put(scene, toggle, width - x - (portrait ? 175 : 163), y + 22, portrait ? 175 : 163, portrait ? 45 : 38);
        }

        private void Guide(double x, double y, string key, string label)
        {
            double keyWidth = key == "ENTER" ? (portrait ? 73 : 64) : (portrait ? 64 : 57);
            var keycap = new Border
            {
                BorderBrush = Solid(Paper, 65), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
                Background = Solid(Paper, 9),
                Child = Text(key, Mono, portrait ? 17 : 14, Paper, FontWeights.Bold),
            };
            var keyText = (TextBlock)keycap.Child;
            keyText.HorizontalAlignment = HorizontalAlignment.Center;
            keyText.VerticalAlignment = VerticalAlignment.Center;
            Put(scene, keycap, x, y, keyWidth, portrait ? 39 : 32);
            Put(scene, Text(label, Body, portrait ? 21 : 16, Breath), x + keyWidth + 12, y + (portrait ? 5 : 4), 118, 28);
        }

        private void ShowGame()
        {
            Game game = Current;
            Color accent = game == null ? Orange : game.Accent;
            string theme = game == null ? "flight" : game.Theme;
            SetTheme(theme, accent, game == null ? null : game.Id);
            ClosePreview();
            previewOutline.Fill = Solid(accent);
            cue.Fill = Solid(accent);
            metadata.Foreground = Solid(accent);
            message.Text = "";

            if (game == null)
            {
                deckCount.Text = "—";
                collectionCount.Text = starting ? "LENDO O ACERVO" : "0 JOGOS";
                metadata.Text = "MAME";
                title.Text = starting ? "VERTICAL ARCADE" : "ACERVO VAZIO";
                subtitle.Text = "";
                mediaStatus.Text = "—";
                emptyPreview.Text = loadError ?? (starting ? "Lendo as ROMs…" : "Adicione jogos à pasta roms.");
                play.Visibility = Visibility.Collapsed;
                return;
            }

            int count = games.Count;
            deckCount.Text = (Wrap(target) + 1).ToString("00") + " / " + count.ToString("00");
            int available = games.FindAll(entry => entry.Available).Count;
            collectionCount.Text = available + (available == 1 ? " JOGÁVEL" : " JOGÁVEIS") + "  /  " + count + (count == 1 ? " JOGO" : " JOGOS");
            metadata.Text = game.Company.ToUpperInvariant() + "   /   " + game.Year;
            title.Text = game.Title;
            subtitle.Text = game.Subtitle;
            AutomationProperties.SetName(title, game.Description);
            play.Visibility = Visibility.Visible;
            play.IsEnabled = game.Available;
            play.Background = Solid(accent, game.Available ? (byte)255 : (byte)36);
            play.BorderBrush = Solid(accent, game.Available ? (byte)255 : (byte)100);
            play.BorderThickness = new Thickness(1);
            playText.Foreground = Solid(game.Available ? Ink : Paper);
            playText.Text = game.Available ? "▶   JOGAR" : "ROM INCOMPLETA";
            AutomationProperties.SetName(play, game.Available ? "Jogar " + game.Description : "ROM incompleta");
            string posterPath = Path.Combine(assets, "video", game.Id + ".jpg");
            previewPoster.Source = Bitmap(posterPath, false);
            if (game.Available)
            {
                emptyPreview.Text = previewPoster.Source == null ? "Prévia indisponível" : "";
                mediaStatus.Text = previewPoster.Source == null ? "—" : "IMAGEM";
                videoDelay.Start();
            }
            else
            {
                emptyPreview.Text = "Arquivos da ROM faltando";
                mediaStatus.Text = "PENDENTE";
                message.Text = String.IsNullOrWhiteSpace(game.Missing)
                    ? "O MAME não conseguiu validar esta ROM."
                    : "Arquivos necessários: " + game.Missing;
            }
            play.ToolTip = game.Available ? game.Description : message.Text;
        }

        private void SetTheme(string theme, Color accent, string machine)
        {
            string art = Path.Combine(assets, "temas");
            string variant = portrait ? "-retrato.png" : ".png";
            string individual = machine == null ? "" : Path.Combine(art, machine + variant);
            string key = File.Exists(individual) ? individual : theme;
            if (visibleTheme != key)
            {
                var bitmap = Bitmap(individual, true) ?? Bitmap(Path.Combine(art, theme + variant), true)
                    ?? Bitmap(Path.Combine(art, theme + "-retrato.png"), true)
                    ?? Bitmap(Path.Combine(art, "flight-retrato.png"), true);
                if (bitmap != null)
                {
                    themePicture.Fill = new ImageBrush(bitmap)
                    {
                        Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
                    };
                    if (visibleTheme != null)
                        themePicture.BeginAnimation(OpacityProperty, new DoubleAnimation(0.56, 1, TimeSpan.FromMilliseconds(260)));
                }
                visibleTheme = key;
            }
            var tint = new RadialGradientBrush
            {
                Center = new Point(0.17, portrait ? 0.25 : 0.48), RadiusX = 0.59, RadiusY = 0.55,
                GradientOrigin = new Point(0.17, portrait ? 0.25 : 0.48),
            };
            tint.GradientStops.Add(Stop(accent, 33, 0));
            tint.GradientStops.Add(Stop(accent, 0, 1));
            themeTint.Fill = tint;
            halo.Fill = new RadialGradientBrush(Alpha(accent, 74), Alpha(accent, 0));
        }

        private void StartPreview()
        {
            if (!IsVisible || Current == null || !Current.Available || runningGame != null) return;
            string path = Path.Combine(assets, "video", Current.Id + ".mp4");
            if (!File.Exists(path)) return;
            var player = new MediaElement
            {
                LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, IsMuted = true,
                Stretch = Stretch.Uniform, ScrubbingEnabled = true, Opacity = 0,
            };
            player.MediaOpened += delegate
            {
                if (media != player) return;
                emptyPreview.Text = "";
                mediaStatus.Text = "VÍDEO";
                player.Opacity = 1;
            };
            player.MediaEnded += delegate
            {
                if (media != player) return;
                player.Position = TimeSpan.Zero;
                player.Play();
            };
            player.MediaFailed += delegate
            {
                if (media != player) return;
                player.Opacity = 0;
                if (previewPoster.Source == null) emptyPreview.Text = "Prévia indisponível";
                mediaStatus.Text = previewPoster.Source == null ? "—" : "IMAGEM";
            };
            media = player;
            preview.Children.Add(player);
            player.Source = new Uri(path);
            player.Play();
        }

        private void ClosePreview()
        {
            videoDelay.Stop();
            if (media == null) return;
            var player = media;
            media = null;
            player.Close();
            preview.Children.Remove(player);
        }

        private int Wrap(int position)
        {
            int index = position % games.Count;
            return index < 0 ? index + games.Count : index;
        }

        private void Move(int steps)
        {
            if (games.Count < 2 || steps == 0 || runningGame != null) return;
            target += steps;
            wheelStart = wheelPosition;
            if (Math.Abs(target - wheelStart) > WheelSlots + 0.5)
            {
                StopRotation();
                wheelPosition = target;
            }
            else
            {
                if (!rotation.IsRunning) CompositionTarget.Rendering += Spin;
                rotation.Restart();
            }
            PopulateWheel();
            ShowGame();
        }

        private void Spin(object sender, EventArgs e)
        {
            double progress = Math.Min(rotation.Elapsed.TotalMilliseconds / 220, 1);
            wheelPosition = wheelStart + (target - wheelStart) * (1 - Math.Pow(1 - progress, 3));
            PositionCards();
            if (progress >= 1)
            {
                StopRotation();
                PopulateWheel();
            }
        }

        private void StopRotation()
        {
            if (!rotation.IsRunning) return;
            rotation.Stop();
            CompositionTarget.Rendering -= Spin;
        }

        private int WheelSlots { get { return portrait ? 5 : 3; } }

        private void PopulateWheel()
        {
            if (deck == null) return;
            deck.Children.Clear();
            cards.Clear();
            int first = Math.Min((int)Math.Floor(wheelPosition), target) - WheelSlots;
            int last = Math.Max((int)Math.Ceiling(wheelPosition), target) + WheelSlots;
            for (int slot = first; games.Count > 0 && slot <= last; slot++)
            {
                if (slot < target - (games.Count - 1) / 2 || slot > target + games.Count / 2) continue;
                int index = slot;
                Card card = BuildCard(games[Wrap(index)], index == target);
                card.Button.Click += delegate { if (index == target) Launch(); else Move(index - target); };
                cards.Add(index, card);
                deck.Children.Add(card.Button);
            }
            PositionCards();
        }

        private void PositionCards()
        {
            foreach (var pair in cards)
            {
                double distance = pair.Key - wheelPosition;
                double depth = Math.Abs(distance);
                Card card = pair.Value;
                double step = portrait ? 123 : 82;
                double bend = portrait ? 250 * (1 - Math.Exp(-depth * depth / 16)) : 19 * depth * depth;
                double left = (portrait ? 557 : 992) + bend;
                Canvas.SetLeft(card.Button, left);
                Canvas.SetTop(card.Button, wheelCenter + step * distance - card.Button.Height / 2);
                card.Angle.Angle = -distance * (portrait ? 6.9 : 7.5);
                double fade = portrait ? 0.095 : 0.13;
                card.Button.Opacity = pair.Key == target ? 1 : Math.Max(0, 0.96 - depth * fade);
                card.Button.IsHitTestVisible = depth < WheelSlots + 0.2;
                System.Windows.Controls.Panel.SetZIndex(card.Button, pair.Key == target ? 15 : 9 - (int)Math.Round(depth));
            }
        }

        private sealed class Card
        {
            public Button Button;
            public RotateTransform Angle;
        }

        private Card BuildCard(Game game, bool selected)
        {
            double w = portrait ? (selected ? 302 : 284) : (selected ? 350 : 331);
            double h = portrait ? (selected ? 112 : 98) : (selected ? 84 : 72);
            Color foreground = selected ? Ink : Paper;
            var content = new Canvas { Width = w, Height = h, IsHitTestVisible = false, ClipToBounds = true };
            Color accent = game.Accent;
            Put(content, new ShapePath
            {
                Data = Geometry.Parse("M 0,0 L 0,120 L 63,120 L 148,0 Z"),
                Fill = Solid(selected ? Colors.White : accent, selected ? (byte)48 : (byte)25),
                Stretch = Stretch.Fill,
            }, w - 117, 0, 115, h);
            Panel(content, 0, 0, selected ? 7 : 4, h, Solid(accent, selected ? (byte)255 : (byte)170));
            double inset = portrait ? 20 : 21;
            string logoPath = Path.Combine(assets, "artes-roleta", game.Id + ".png");
            BitmapSource logo = Bitmap(logoPath, true);
            if (logo != null)
            {
                Put(content, new Image { Source = logo, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left },
                    inset, 9, w - 58, h - 18);
            }
            else
            {
                bool hasSubtitle = game.Subtitle.Length > 0;
                var wordmark = Text(game.Title, Display, portrait ? 46 : 39, foreground, FontWeights.Bold);
                wordmark.FontStyle = FontStyles.Italic;
                wordmark.Padding = new Thickness(0, 0, 8, 0);
                var fitting = new Viewbox
                {
                    Child = wordmark, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
                    HorizontalAlignment = HorizontalAlignment.Left,
                };
                Put(content, fitting, inset, hasSubtitle ? 4 : 0, w - 55, hasSubtitle ? h * 0.65 : h);
                if (hasSubtitle)
                {
                    var sub = Text(game.Subtitle, Mono, portrait ? 12 : 11, foreground, FontWeights.Bold);
                    sub.Opacity = 0.82;
                    Put(content, sub, inset + 2, h * 0.69, w - 42, 20);
                }
            }
            if (selected)
            {
                var pointer = Text(game.Available ? "›" : "!", Display, portrait ? 43 : 36, Ink, FontWeights.Bold);
                Put(content, pointer, w - 34, h / 2 - 28, 29, 55);
            }
            else if (!game.Available)
            {
                Put(content, Text("!", Mono, 17, accent, FontWeights.Bold), w - 25, h / 2 - 11, 20, 25);
            }
            var button = Action(content);
            button.Background = selected
                ? Wash(0, 0, 1, 0, Stop(Rgb(255, 236, 207), 255, 0), Stop(accent, 255, 1))
                : Wash(0, 0, 1, 1, Stop(Rgb(38, 39, 49), 255, 0), Stop(Rgb(17, 20, 30), 255, 1));
            button.BorderBrush = Solid(selected ? accent : Paper, selected ? (byte)255 : (byte)84);
            button.BorderThickness = new Thickness(selected ? 1.7 : 1);
            button.Width = w;
            button.Height = h;
            button.RenderTransformOrigin = new Point(0.54, 0.5);
            var angle = new RotateTransform();
            button.RenderTransform = angle;
            if (selected)
                button.Effect = new DropShadowEffect { BlurRadius = 22, Color = accent, Opacity = 0.36, ShadowDepth = 0 };
            AutomationProperties.SetName(button, game.Description + (selected ? ", selecionado" : "") + (game.Available ? "" : ", ROM incompleta"));
            return new Card { Button = button, Angle = angle };
        }

        private void HandleKey(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Up: Move(-1); break;
                case Key.Down: Move(1); break;
                case Key.PageUp: Move(-Math.Min(5, games.Count - 1)); break;
                case Key.PageDown: Move(Math.Min(5, games.Count - 1)); break;
                case Key.Home: if (Current != null) Move(-Wrap(target)); break;
                case Key.End: if (Current != null) Move(games.Count - 1 - Wrap(target)); break;
                case Key.Space:
                case Key.Enter: if (!e.IsRepeat) Launch(); break;
                case Key.F11: if (!e.IsRepeat) SetFullscreen(!fullscreen); break;
                case Key.Escape: Close(); break;
                default: return;
            }
            e.Handled = true;
        }

        private async void Launch()
        {
            Game game = Current;
            if (game == null || !game.Available || runningGame != null) return;
            ClosePreview();
            try
            {
                var display = Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle);
                string videoOptions = " -rotate -noror -norol -noautoror -noautorol -keepaspect -unevenstretch -nowindow -noswitchres";
                string screen = " -screen0 \"" + display.DeviceName + "\"";
                var setup = new ProcessStartInfo(Path.Combine(root, "mame64.exe"), game.Id + videoOptions + screen)
                {
                    WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
                };
                using (var process = Process.Start(setup))
                {
                    runningGame = process;
                    Task<string> errors = process.StandardError.ReadToEndAsync();
                    Hide();
                    await Task.Run(() => process.WaitForExit());
                    string details = await errors;
                    runningGame = null;
                    Show();
                    Activate();
                    if (process.ExitCode != 0)
                        message.Text = "O MAME não abriu este jogo. " + details.Trim().Split('\n')[0].Trim();
                }
            }
            catch (Exception error)
            {
                runningGame = null;
                if (!IsVisible) Show();
                message.Text = "Falha ao abrir o MAME. " + error.Message;
            }
            videoDelay.Start();
        }

        [DllImport("xinput1_4.dll")]
        private static extern uint XInputGetState(int user, out PadState state);

        [StructLayout(LayoutKind.Sequential)]
        private struct PadState
        {
            public uint Packet;
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short LeftX, LeftY, RightX, RightY;
        }

        private void PollController(object sender, EventArgs e)
        {
            PadState state;
            try { if (XInputGetState(0, out state) != 0) return; }
            catch (DllNotFoundException) { controllerTimer.Stop(); return; }
            ushort buttons = state.Buttons;
            if (state.LeftY > 18000) buttons |= 1;
            if (state.LeftY < -18000) buttons |= 2;
            int pressed = buttons & ~previousPad;
            previousPad = buttons;
            if (!IsActive || runningGame != null) return;
            if ((pressed & 1) != 0) Move(-1);
            if ((pressed & 2) != 0) Move(1);
            if ((pressed & 0x1000) != 0) Launch();
        }

        private BitmapSource Bitmap(string path, bool cache)
        {
            BitmapSource existing;
            if (cache && images.TryGetValue(path, out existing)) return existing;
            if (!File.Exists(path)) return null;
            try
            {
                BitmapDecoder decoder;
                using (var stream = File.OpenRead(path))
                    decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                BitmapSource source = decoder.Frames[0];
                source.Freeze();
                if (cache) images[path] = source;
                return source;
            }
            catch (IOException) { return null; }
            catch (NotSupportedException) { return null; }
        }

        private static Button Action(FrameworkElement child)
        {
            var frame = new FrameworkElementFactory(typeof(Border));
            frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            frame.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background")
                { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            frame.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush")
                { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            frame.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness")
                { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            frame.AppendChild(presenter);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = frame };
            var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(OpacityProperty, 0.89));
            template.Triggers.Add(hover);
            return new Button { Content = child, Template = template, Focusable = false, Cursor = Cursors.Hand };
        }

        private static TextBlock Text(string value, FontFamily font, double size, Color color, FontWeight? weight = null)
        {
            return new TextBlock
            {
                Text = value, FontFamily = font, FontSize = size, Foreground = Solid(color),
                FontWeight = weight ?? FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis,
            };
        }

        private static Rectangle Panel(Canvas parent, double x, double y, double w, double h, Brush brush)
        {
            var rect = new Rectangle { Fill = brush, IsHitTestVisible = false };
            Put(parent, rect, x, y, w, h);
            return rect;
        }

        private static void Put(Canvas parent, FrameworkElement element, double x, double y, double w, double h)
        {
            element.Width = w;
            element.Height = h;
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            parent.Children.Add(element);
        }

        private static Color Rgb(byte r, byte g, byte b) { return Color.FromRgb(r, g, b); }
        private static Color Alpha(Color color, byte alpha) { return Color.FromArgb(alpha, color.R, color.G, color.B); }
        private static SolidColorBrush Solid(Color color, byte alpha = 255) { return new SolidColorBrush(Alpha(color, alpha)); }
        private static GradientStop Stop(Color color, byte alpha, double position) { return new GradientStop(Alpha(color, alpha), position); }

        private static Brush Wash(double x1, double y1, double x2, double y2, params GradientStop[] stops)
        {
            return new LinearGradientBrush(new GradientStopCollection(stops), new Point(x1, y1), new Point(x2, y2));
        }
    }
}
