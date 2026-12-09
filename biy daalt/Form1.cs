using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Media;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Data.SqlClient;

namespace biy_daalt
{
    public partial class Form1 : Form
    {
        private enum GameMode
        {
            Menu,
            Instruments,
            Animals
        }

        private readonly string _connectionString =
            @"Server=localhost\SQLEXPRESS;Database=MyWindowsFormDB;Trusted_Connection=True;TrustServerCertificate=True;";

        private GameMode _currentMode = GameMode.Menu;
        private Rectangle _instrumentMenuRect;
        private Rectangle _animalMenuRect;
        private float _instrumentMenuScale = 1.0f;
        private float _animalMenuScale = 1.0f;

        private Image? _hugjimMenuImage;
        private Image? _amitanMenuImage;

        private readonly List<InstrumentCard> _cards = new List<InstrumentCard>();
        private readonly List<FloatingEffect> _effects = new List<FloatingEffect>();
        private readonly List<Explosion> _explosions = new List<Explosion>();
        private readonly System.Windows.Forms.Timer _animTimer;
        private readonly Random _rng = new Random();

        private byte[]? _victorySoundBytes;
        private Image? _victoryImage;
        private VictoryBanner? _victoryBanner;
        private bool _returnToMenuPending = false;

        private SoundPlayer? _activePlayer;
        private MemoryStream? _activeSoundStream;
        private readonly object _soundLock = new object();

        // Тэсрэлтийн үеийн зөөлөн чичиргээ
        private float _shakeMagnitude = 0f;

        // 7 бөөрөнхий индикаторын төлөв (0 = энгийн, 1 = ногоон/зөв)
        private readonly int[] _circleStates = new int[7];
        private readonly List<RectangleF> _circleBounds = new List<RectangleF>();
        private int _nextCircleIndex = 0;

        // Цаасан шувууны төлөв
        private PointF _birdPos = new PointF(200, 160);
        private PointF _birdTargetPos = new PointF(200, 160);
        private int _targetCardIndex = -1;
        private float _birdWingPhase = 0f;
        private float _birdGlidePhase = 0f;
        private float _birdTiltAngle = 0f;

        // Дэлгэцийн голд гарах том ЗӨВ / БУРУУ тэмдэг
        private BigFeedback? _bigFeedback;

        private readonly Color[] _cardAccents = new[]
        {
            Color.FromArgb(255, 232, 238), // Зөөлөн ягаан
            Color.FromArgb(228, 245, 255), // Зөөлөн цэнхэр
            Color.FromArgb(232, 252, 238), // Зөөлөн ногоон
            Color.FromArgb(255, 246, 219), // Зөөлөн шар
            Color.FromArgb(243, 234, 255), // Зөөлөн нил ягаан
            Color.FromArgb(255, 239, 224)  // Зөөлөн улбар шар
        };

        private readonly string[] _symbols = new[] { "♪", "♫", "✦", "★", "♥" };

        public Form1()
        {
            InitializeComponent();

            this.BackColor = Color.FromArgb(224, 244, 255);
            this.WindowState = FormWindowState.Maximized;
            this.DoubleBuffered = true;
            this.KeyPreview = true;
            this.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                {
                    if (_currentMode != GameMode.Menu)
                    {
                        ReturnToMenu();
                    }
                    else
                    {
                        this.Close();
                    }
                }
            };

            this.FormClosed += (s, e) =>
            {
                _animTimer?.Stop();
                _animTimer?.Dispose();
                lock (_soundLock)
                {
                    _activePlayer?.Stop();
                    _activePlayer?.Dispose();
                    _activeSoundStream?.Dispose();
                }
                ClearLoadedCards();
                _victoryImage?.Dispose();
                _hugjimMenuImage?.Dispose();
                _amitanMenuImage?.Dispose();
            };

            _animTimer = new System.Windows.Forms.Timer { Interval = 25 };
            _animTimer.Tick += AnimTimer_Tick;
            _animTimer.Start();

            LoadVictorySoundFromDatabase();
            LoadVictoryImageFromDatabase();
            LoadMenuImages();
            LayoutMenuButtons();

            this.Resize += (s, e) =>
            {
                if (_currentMode == GameMode.Menu)
                {
                    LayoutMenuButtons();
                }
                else
                {
                    LayoutCirclesAndCards();
                    UpdateBirdTargetPosition();
                }
                this.Invalidate();
            };
        }

        private void LoadMenuImages()
        {
            _hugjimMenuImage?.Dispose();
            _amitanMenuImage?.Dispose();

            _hugjimMenuImage = LoadImageFromDbOrFile("hugjim", @"C:\biydaalt\hugjim.png");
            _amitanMenuImage = LoadImageFromDbOrFile("amitan", @"C:\biydaalt\amitan.png");
        }

        private Image? LoadImageFromDbOrFile(string imageKey, string fallbackPath)
        {
            try
            {
                string query = "SELECT ImageData FROM dbo.GameImages WHERE ImageKey = @Key";
                using (SqlConnection conn = new SqlConnection(_connectionString))
                using (SqlCommand cmd = new SqlCommand(query, conn))
                {
                    cmd.Parameters.Add("@Key", SqlDbType.NVarChar, 50).Value = imageKey;
                    conn.Open();
                    object? result = cmd.ExecuteScalar();
                    if (result is byte[] bytes && bytes.Length > 0)
                    {
                        using (MemoryStream ms = new MemoryStream(bytes))
                        using (Image temp = Image.FromStream(ms))
                        {
                            return new Bitmap(temp);
                        }
                    }
                }
            }
            catch
            {
                // Хүснэгт эсвэл бичлэг байхгүй үед доорх файл замаар уншина
            }

            try
            {
                if (File.Exists(fallbackPath))
                {
                    using (Image temp = Image.FromFile(fallbackPath))
                    {
                        return new Bitmap(temp);
                    }
                }
            }
            catch
            {
                // Файл уншихад алдаа гарвал null буцаана
            }

            return null;
        }

        private void ClearLoadedCards()
        {
            foreach (var card in _cards)
            {
                card.InstrumentImage?.Dispose();
            }
            _cards.Clear();
        }

        private void ReturnToMenu()
        {
            ClearLoadedCards();
            _effects.Clear();
            _explosions.Clear();
            _bigFeedback = null;
            _victoryBanner = null;
            _returnToMenuPending = false;
            _shakeMagnitude = 0f;
            Array.Clear(_circleStates, 0, _circleStates.Length);
            _nextCircleIndex = 0;
            _targetCardIndex = -1;
            _currentMode = GameMode.Menu;
            LayoutMenuButtons();
            this.Invalidate();
        }

        private void StartGameMode(GameMode mode)
        {
            ClearLoadedCards();
            _effects.Clear();
            _explosions.Clear();
            _bigFeedback = null;
            _victoryBanner = null;
            _returnToMenuPending = false;
            _shakeMagnitude = 0f;
            Array.Clear(_circleStates, 0, _circleStates.Length);
            _nextCircleIndex = 0;

            _currentMode = mode;

            string tableName = mode == GameMode.Animals
                ? "dbo.Animals"
                : "dbo.MusicalInstruments";

            LoadItemsFromDatabase(tableName);
            PickNextTargetInstrument();

            int startX = Math.Max(100, this.ClientSize.Width / 2);
            int startY = Math.Max(100, this.ClientSize.Height / 3);
            _birdPos = new PointF(startX, startY);

            LayoutCirclesAndCards();
            this.Invalidate();
        }

        private void LayoutMenuButtons()
        {
            int w = Math.Max(500, this.ClientSize.Width);
            int h = Math.Max(400, this.ClientSize.Height);

            int cardW = Math.Min(420, Math.Max(240, w / 3));
            int cardH = Math.Min(340, Math.Max(210, h / 2));
            int gap = Math.Max(45, w / 14);

            int totalW = cardW * 2 + gap;
            int startX = (w - totalW) / 2;
            int startY = (h - cardH) / 2;

            _instrumentMenuRect = new Rectangle(startX, startY, cardW, cardH);
            _animalMenuRect = new Rectangle(startX + cardW + gap, startY, cardW, cardH);
        }

        private void LoadItemsFromDatabase(string tableName)
        {
            string query = $"SELECT Id, Name, ImageData, SoundData FROM {tableName} ORDER BY Id";

            try
            {
                using (SqlConnection conn = new SqlConnection(_connectionString))
                using (SqlCommand cmd = new SqlCommand(query, conn))
                {
                    conn.Open();
                    using (SqlDataReader reader = cmd.ExecuteReader())
                    {
                        int index = 0;
                        while (reader.Read())
                        {
                            int id = reader.GetInt32(0);
                            string name = reader.GetString(1);
                            byte[] imageBytes = (byte[])reader["ImageData"];
                            byte[] soundBytes = (byte[])reader["SoundData"];

                            Image img;
                            using (MemoryStream ms = new MemoryStream(imageBytes))
                            using (Image temp = Image.FromStream(ms))
                            {
                                img = new Bitmap(temp);
                            }

                            Color accent = _cardAccents[index % _cardAccents.Length];
                            index++;

                            _cards.Add(new InstrumentCard
                            {
                                Id = id,
                                Name = name,
                                InstrumentImage = img,
                                SoundBytes = soundBytes,
                                BaseColor = accent,
                                CurrentScale = 1.0f,
                                TargetScale = 1.0f,
                                HighlightAlpha = 0f
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Өгөгдлийн сантай холбогдоход алдаа гарлаа:\n" + ex.Message,
                    "Алдаа", MessageBoxButtons.OK, MessageBoxIcon.Error);
                ReturnToMenu();
            }
        }

        private void LoadVictorySoundFromDatabase()
        {
            string query = "SELECT SoundData FROM dbo.GameSounds WHERE SoundKey = N'victory'";

            try
            {
                using (SqlConnection conn = new SqlConnection(_connectionString))
                using (SqlCommand cmd = new SqlCommand(query, conn))
                {
                    conn.Open();
                    object? result = cmd.ExecuteScalar();
                    if (result is byte[] bytes && bytes.Length > 0)
                    {
                        _victorySoundBytes = bytes;
                    }
                }
            }
            catch
            {
                // Хэрэв GameSounds хүснэгт хараахан үүсээгүй бол тоглоомыг гацаахгүй
            }
        }

        private void LoadVictoryImageFromDatabase()
        {
            string query = "SELECT ImageData FROM dbo.GameImages WHERE ImageKey = N'ylalt'";

            try
            {
                using (SqlConnection conn = new SqlConnection(_connectionString))
                using (SqlCommand cmd = new SqlCommand(query, conn))
                {
                    conn.Open();
                    object? result = cmd.ExecuteScalar();
                    if (result is byte[] bytes && bytes.Length > 0)
                    {
                        using (MemoryStream ms = new MemoryStream(bytes))
                        using (Image temp = Image.FromStream(ms))
                        {
                            _victoryImage = new Bitmap(temp);
                        }
                    }
                }
            }
            catch
            {
                // Хэрэв GameImages хүснэгт хараахан үүсээгүй бол тоглоомыг гацаахгүй
            }
        }

        private void PlaySoundBytes(byte[]? soundBytes)
        {
            if (soundBytes == null || soundBytes.Length == 0) return;

            lock (_soundLock)
            {
                try
                {
                    _activePlayer?.Stop();
                    _activePlayer?.Dispose();
                    _activeSoundStream?.Dispose();

                    _activeSoundStream = new MemoryStream(soundBytes);
                    _activePlayer = new SoundPlayer(_activeSoundStream);
                    _activePlayer.Play();
                }
                catch
                {
                    // Дууны форматтай холбоотой алдаа гарсан ч гацаахгүй
                }
            }
        }

        private void LayoutCirclesAndCards()
        {
            int w = Math.Max(500, this.ClientSize.Width);
            int h = Math.Max(400, this.ClientSize.Height);

            // 1. Дээд талд 7 бөөрөнхийг голлуулан эгнүүлэх
            _circleBounds.Clear();
            int circleCount = _circleStates.Length;
            float diameter = Math.Max(28f, Math.Min(44f, w / 30f));
            float gap = Math.Max(12f, diameter * 0.45f);
            float totalCirclesW = circleCount * diameter + (circleCount - 1) * gap;
            float circleStartX = (w - totalCirclesW) / 2f;
            float circleY = 22f;

            for (int i = 0; i < circleCount; i++)
            {
                float cx = circleStartX + i * (diameter + gap);
                _circleBounds.Add(new RectangleF(cx, circleY, diameter, diameter));
            }

            // 2. Картуудыг 7 бөөрөнхийн доор байрлуулах
            if (_cards.Count == 0) return;

            int cols = 3;
            int rows = (int)Math.Ceiling(_cards.Count / (double)cols);

            int topArea = (int)(circleY + diameter + 28f);
            int padX = 70;
            int bottomPad = 45;
            int gapX = 45;
            int gapY = 40;

            int usableH = Math.Max(220, h - topArea - bottomPad);
            int cellW = Math.Max(140, (w - padX * 2 - gapX * (cols - 1)) / cols);
            int cellH = Math.Max(130, (usableH - gapY * (rows - 1)) / rows);

            int gridW = cols * cellW + (cols - 1) * gapX;
            int gridH = rows * cellH + (rows - 1) * gapY;

            int startX = (w - gridW) / 2;
            int startY = topArea + Math.Max(0, (usableH - gridH) / 2);

            for (int i = 0; i < _cards.Count; i++)
            {
                int r = i / cols;
                int c = i % cols;

                int x = startX + c * (cellW + gapX);
                int y = startY + r * (cellH + gapY);

                _cards[i].BaseBounds = new Rectangle(x, y, cellW, cellH);
            }

            UpdateBirdTargetPosition();
            this.Invalidate();
        }

        private bool MarkNextCircle(bool isCorrect)
        {
            if (!isCorrect)
            {
                Array.Clear(_circleStates, 0, _circleStates.Length);
                _nextCircleIndex = 0;
                return false;
            }

            if (_nextCircleIndex >= _circleStates.Length)
            {
                Array.Clear(_circleStates, 0, _circleStates.Length);
                _nextCircleIndex = 0;
            }

            _circleStates[_nextCircleIndex] = 1;
            _nextCircleIndex++;

            bool wonAllSeven = false;

            if (_nextCircleIndex == _circleStates.Length)
            {
                wonAllSeven = true;
                _returnToMenuPending = true;
                LaunchBombExplosions();

                _victoryBanner = new VictoryBanner
                {
                    Scale = 0.35f,
                    Alpha = 1.0f,
                    AgeTicks = 0
                };

                Array.Clear(_circleStates, 0, _circleStates.Length);
                _nextCircleIndex = 0;
            }

            return wonAllSeven;
        }

        private void LaunchBombExplosions()
        {
            int w = Math.Max(600, this.ClientSize.Width);
            int h = Math.Max(400, this.ClientSize.Height);

            Color[] burstPalette = new[]
            {
                Color.FromArgb(255, 110, 45),
                Color.FromArgb(255, 205, 50),
                Color.FromArgb(235, 65, 85),
                Color.FromArgb(80, 195, 255),
                Color.FromArgb(180, 110, 255),
                Color.FromArgb(65, 205, 130)
            };

            int bombCount = 16;
            for (int b = 0; b < bombCount; b++)
            {
                float ex = _rng.Next((int)(w * 0.08f), (int)(w * 0.92f));
                float ey = _rng.Next((int)(h * 0.14f), (int)(h * 0.88f));
                Color mainColor = burstPalette[b % burstPalette.Length];

                var sparks = new List<ExplosionSpark>();
                int sparkCount = 18;
                for (int s = 0; s < sparkCount; s++)
                {
                    double angle = (Math.PI * 2.0 * s / sparkCount) + (_rng.NextDouble() * 0.25 - 0.125);
                    float speed = (float)(_rng.NextDouble() * 2.6 + 1.6);
                    sparks.Add(new ExplosionSpark
                    {
                        X = ex,
                        Y = ey,
                        Vx = (float)Math.Cos(angle) * speed,
                        Vy = (float)Math.Sin(angle) * speed,
                        Radius = (float)(_rng.NextDouble() * 5.0 + 4.0),
                        Color = s % 2 == 0 ? mainColor : Color.FromArgb(255, 235, 120)
                    });
                }

                _explosions.Add(new Explosion
                {
                    CenterX = ex,
                    CenterY = ey,
                    Radius = 12f,
                    MaxRadius = _rng.Next(95, 150),
                    Alpha = 1.0f,
                    Color = mainColor,
                    Sparks = sparks
                });
            }

            _shakeMagnitude = 5.5f;
        }

        private void PickNextTargetInstrument()
        {
            if (_cards.Count == 0)
            {
                _targetCardIndex = -1;
                return;
            }

            if (_cards.Count == 1)
            {
                _targetCardIndex = 0;
            }
            else
            {
                int next;
                do
                {
                    next = _rng.Next(_cards.Count);
                } while (next == _targetCardIndex);
                _targetCardIndex = next;
            }

            UpdateBirdTargetPosition();
        }

        private void UpdateBirdTargetPosition()
        {
            if (_targetCardIndex < 0 || _targetCardIndex >= _cards.Count) return;

            Rectangle b = _cards[_targetCardIndex].BaseBounds;
            if (b.Width <= 0 || b.Height <= 0) return;

            _birdTargetPos = new PointF(b.X + b.Width / 2f, b.Y + b.Height / 2f);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);

            if (e.Button != MouseButtons.Left) return;

            if (_currentMode == GameMode.Menu)
            {
                if (_instrumentMenuRect.Contains(e.Location))
                {
                    _instrumentMenuScale = 1.08f;
                    StartGameMode(GameMode.Instruments);
                    return;
                }

                if (_animalMenuRect.Contains(e.Location))
                {
                    _animalMenuScale = 1.08f;
                    StartGameMode(GameMode.Animals);
                    return;
                }

                return;
            }

            for (int i = 0; i < _cards.Count; i++)
            {
                if (_cards[i].GetScaledBounds().Contains(e.Location))
                {
                    bool isCorrect = (i == _targetCardIndex);
                    TriggerInstrument(_cards[i], e.Location, isCorrect);
                    break;
                }
            }
        }

        private void TriggerInstrument(InstrumentCard card, Point clickPoint, bool isCorrect)
        {
            if ((DateTime.Now - card.LastPlayed).TotalMilliseconds < 150)
                return;

            card.LastPlayed = DateTime.Now;

            card.CurrentScale = 1.12f;
            card.TargetScale = 1.0f;
            card.HighlightAlpha = 1.0f;
            bool wonAllSeven = MarkNextCircle(isCorrect);

            if (wonAllSeven && _victorySoundBytes != null && _victorySoundBytes.Length > 0)
            {
                PlaySoundBytes(_victorySoundBytes);
            }
            else
            {
                PlaySoundBytes(card.SoundBytes);
            }

            if (isCorrect)
            {
                _bigFeedback = new BigFeedback
                {
                    Symbol = "✓",
                    Color = Color.FromArgb(24, 165, 88),
                    BgColor = Color.FromArgb(232, 252, 239),
                    Alpha = 1.0f,
                    Scale = 0.6f
                };

                PickNextTargetInstrument();
            }
            else
            {
                _bigFeedback = new BigFeedback
                {
                    Symbol = "✕",
                    Color = Color.FromArgb(215, 48, 56),
                    BgColor = Color.FromArgb(255, 235, 238),
                    Alpha = 1.0f,
                    Scale = 0.6f
                };
            }

            Rectangle bounds = card.GetScaledBounds();
            int spawnCount = isCorrect ? 6 : 3;
            for (int i = 0; i < spawnCount && _effects.Count < 45; i++)
            {
                float sx = clickPoint.X + _rng.Next(-40, 41);
                float sy = clickPoint.Y + _rng.Next(-20, 21);
                sx = Math.Max(bounds.Left + 15, Math.Min(bounds.Right - 25, sx));

                Color symColor = isCorrect
                    ? Color.FromArgb(_rng.Next(40, 120), _rng.Next(140, 210), _rng.Next(70, 130))
                    : Color.FromArgb(_rng.Next(180, 235), _rng.Next(50, 100), _rng.Next(60, 100));

                _effects.Add(new FloatingEffect
                {
                    Symbol = isCorrect ? _symbols[_rng.Next(_symbols.Length)] : "✕",
                    X = sx,
                    Y = sy,
                    Vx = (float)(_rng.NextDouble() * 1.4 - 0.7),
                    Vy = -(float)(_rng.NextDouble() * 2.0 + 1.5),
                    FontSize = _rng.Next(26, 38),
                    Alpha = 1.0f,
                    Color = symColor
                });
            }

            string tableName = _currentMode == GameMode.Animals
                ? "dbo.Animals"
                : "dbo.MusicalInstruments";

            int itemId = card.Id;
            _ = Task.Run(() => IncrementPlayCountAsync(tableName, itemId));

            this.Invalidate();
        }

        private void AnimTimer_Tick(object? sender, EventArgs e)
        {
            bool needsRedraw = false;

            if (Math.Abs(_instrumentMenuScale - 1.0f) > 0.003f)
            {
                _instrumentMenuScale += (1.0f - _instrumentMenuScale) * 0.2f;
                needsRedraw = true;
            }

            if (Math.Abs(_animalMenuScale - 1.0f) > 0.003f)
            {
                _animalMenuScale += (1.0f - _animalMenuScale) * 0.2f;
                needsRedraw = true;
            }

            if (_currentMode == GameMode.Menu)
            {
                if (needsRedraw)
                {
                    this.Invalidate();
                }
                return;
            }

            if (_shakeMagnitude > 0.15f)
            {
                _shakeMagnitude *= 0.88f;
                needsRedraw = true;
            }
            else if (_shakeMagnitude != 0f)
            {
                _shakeMagnitude = 0f;
                needsRedraw = true;
            }

            if (_targetCardIndex >= 0 && _targetCardIndex < _cards.Count)
            {
                _birdWingPhase += 0.16f;
                _birdGlidePhase += 0.05f;

                float dxToTarget = _birdTargetPos.X - _birdPos.X;
                float dyToTarget = _birdTargetPos.Y - _birdPos.Y;
                float dist = (float)Math.Sqrt(dxToTarget * dxToTarget + dyToTarget * dyToTarget);

                float waveAmp = Math.Min(22f, dist * 0.12f + 4f);
                float waveX = (float)Math.Cos(_birdGlidePhase) * (waveAmp * 0.4f);
                float waveY = (float)Math.Sin(_birdGlidePhase * 1.3f) * waveAmp;

                PointF goal = new PointF(_birdTargetPos.X + waveX, _birdTargetPos.Y + waveY);
                float stepX = (goal.X - _birdPos.X) * 0.055f;
                float stepY = (goal.Y - _birdPos.Y) * 0.055f;

                _birdPos.X += stepX;
                _birdPos.Y += stepY;

                float desiredTilt = Math.Max(-15f, Math.Min(15f, stepY * 3.0f));
                _birdTiltAngle += (desiredTilt - _birdTiltAngle) * 0.14f;

                needsRedraw = true;
            }

            foreach (var card in _cards)
            {
                if (Math.Abs(card.CurrentScale - card.TargetScale) > 0.003f)
                {
                    card.CurrentScale += (card.TargetScale - card.CurrentScale) * 0.22f;
                    needsRedraw = true;
                }
                else if (card.CurrentScale != card.TargetScale)
                {
                    card.CurrentScale = card.TargetScale;
                    needsRedraw = true;
                }

                if (card.HighlightAlpha > 0.02f)
                {
                    card.HighlightAlpha *= 0.88f;
                    needsRedraw = true;
                }
                else if (card.HighlightAlpha != 0f)
                {
                    card.HighlightAlpha = 0f;
                    needsRedraw = true;
                }
            }

            if (_bigFeedback != null)
            {
                _bigFeedback.Scale += (1.15f - _bigFeedback.Scale) * 0.25f;
                _bigFeedback.AgeTicks++;
                if (_bigFeedback.AgeTicks > 18)
                {
                    _bigFeedback.Alpha -= 0.07f;
                }

                if (_bigFeedback.Alpha <= 0f)
                {
                    _bigFeedback = null;
                }
                needsRedraw = true;
            }

            if (_victoryBanner != null)
            {
                _victoryBanner.Scale += (1.05f - _victoryBanner.Scale) * 0.18f;
                _victoryBanner.AgeTicks++;
                if (_victoryBanner.AgeTicks > 55)
                {
                    _victoryBanner.Alpha -= 0.035f;
                }

                if (_victoryBanner.Alpha <= 0f)
                {
                    _victoryBanner = null;
                }
                needsRedraw = true;
            }

            for (int i = _explosions.Count - 1; i >= 0; i--)
            {
                var ex = _explosions[i];
                ex.Radius += (ex.MaxRadius - ex.Radius) * 0.065f;
                ex.Alpha -= 0.013f;

                foreach (var sp in ex.Sparks)
                {
                    sp.X += sp.Vx;
                    sp.Y += sp.Vy;
                    sp.Vx *= 0.975f;
                    sp.Vy = sp.Vy * 0.975f + 0.045f;
                    sp.Radius *= 0.982f;
                }

                if (ex.Alpha <= 0f)
                {
                    _explosions.RemoveAt(i);
                }
                needsRedraw = true;
            }

            for (int i = _effects.Count - 1; i >= 0; i--)
            {
                var fx = _effects[i];
                fx.X += fx.Vx;
                fx.Y += fx.Vy;
                fx.Alpha -= 0.026f;

                if (fx.Alpha <= 0f || fx.Y < -60f)
                {
                    _effects.RemoveAt(i);
                }
                needsRedraw = true;
            }

            if (_returnToMenuPending && _victoryBanner == null && _explosions.Count == 0)
            {
                ReturnToMenu();
                return;
            }

            if (needsRedraw)
            {
                this.Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.Low;

            if (_shakeMagnitude > 0.1f)
            {
                float ox = (float)(_rng.NextDouble() * 2.0 - 1.0) * _shakeMagnitude;
                float oy = (float)(_rng.NextDouble() * 2.0 - 1.0) * _shakeMagnitude;
                g.TranslateTransform(ox, oy);
            }

            DrawKidsBackground(g);

            if (_currentMode == GameMode.Menu)
            {
                DrawSelectionMenu(g);
                return;
            }

            DrawProgressCircles(g);

            foreach (var card in _cards)
            {
                Rectangle rect = card.GetScaledBounds();
                if (rect.Width <= 0 || rect.Height <= 0) continue;

                using (GraphicsPath path = CreateRoundedRectangle(rect, 28))
                using (SolidBrush bgBrush = new SolidBrush(card.BaseColor))
                {
                    g.FillPath(bgBrush, path);

                    if (card.HighlightAlpha > 0.02f)
                    {
                        int alpha = Math.Min(255, (int)(card.HighlightAlpha * 230));
                        using (Pen glowPen = new Pen(Color.FromArgb(alpha, 255, 140, 0), 6f))
                        {
                            g.DrawPath(glowPen, path);
                        }
                    }
                    else
                    {
                        using (Pen borderPen = new Pen(Color.FromArgb(110, 110, 135, 165), 2.2f))
                        {
                            g.DrawPath(borderPen, path);
                        }
                    }
                }

                if (card.InstrumentImage != null)
                {
                    int innerPad = 20;
                    int imgBoxW = Math.Max(40, rect.Width - innerPad * 2);
                    int imgBoxH = Math.Max(40, rect.Height - innerPad * 2);

                    float ratioW = (float)imgBoxW / card.InstrumentImage.Width;
                    float ratioH = (float)imgBoxH / card.InstrumentImage.Height;
                    float ratio = Math.Min(ratioW, ratioH);

                    int drawW = (int)(card.InstrumentImage.Width * ratio);
                    int drawH = (int)(card.InstrumentImage.Height * ratio);
                    int drawX = rect.X + (rect.Width - drawW) / 2;
                    int drawY = rect.Y + (rect.Height - drawH) / 2;

                    g.DrawImage(card.InstrumentImage, new Rectangle(drawX, drawY, drawW, drawH));
                }
            }

            if (_targetCardIndex >= 0 && _targetCardIndex < _cards.Count)
            {
                DrawPaperBird(g, _birdPos, _birdWingPhase, _birdTiltAngle, 2.1f);
            }

            foreach (var fx in _effects)
            {
                int a = Math.Max(0, Math.Min(255, (int)(fx.Alpha * 255)));
                Color c = Color.FromArgb(a, fx.Color.R, fx.Color.G, fx.Color.B);

                using (Font font = new Font("Segoe UI Symbol", fx.FontSize, FontStyle.Bold))
                using (SolidBrush brush = new SolidBrush(c))
                {
                    g.DrawString(fx.Symbol, font, brush, fx.X, fx.Y);
                }
            }

            DrawExplosions(g);

            if (_bigFeedback != null)
            {
                DrawBigFeedback(g, _bigFeedback);
            }

            if (_victoryBanner != null && _victoryImage != null)
            {
                DrawVictoryImage(g, _victoryBanner, _victoryImage);
            }
        }

        private void DrawSelectionMenu(Graphics g)
        {
            DrawImageMenuCard(
                g,
                GetScaledRect(_instrumentMenuRect, _instrumentMenuScale),
                Color.FromArgb(255, 244, 214),
                Color.FromArgb(235, 155, 36),
                _hugjimMenuImage);

            DrawImageMenuCard(
                g,
                GetScaledRect(_animalMenuRect, _animalMenuScale),
                Color.FromArgb(228, 250, 236),
                Color.FromArgb(38, 168, 96),
                _amitanMenuImage);
        }

        private static Rectangle GetScaledRect(Rectangle baseRect, float scale)
        {
            int newW = (int)(baseRect.Width * scale);
            int newH = (int)(baseRect.Height * scale);
            int newX = baseRect.X - (newW - baseRect.Width) / 2;
            int newY = baseRect.Y - (newH - baseRect.Height) / 2;
            return new Rectangle(newX, newY, newW, newH);
        }

        private static void DrawImageMenuCard(
            Graphics g,
            Rectangle rect,
            Color fillColor,
            Color accentColor,
            Image? image)
        {
            if (rect.Width <= 0 || rect.Height <= 0) return;

            using (GraphicsPath path = CreateRoundedRectangle(rect, 34))
            using (SolidBrush bgBrush = new SolidBrush(fillColor))
            using (Pen borderPen = new Pen(accentColor, 5f))
            {
                g.FillPath(bgBrush, path);
                g.DrawPath(borderPen, path);
            }

            if (image != null)
            {
                int pad = 24;
                int boxW = Math.Max(40, rect.Width - pad * 2);
                int boxH = Math.Max(40, rect.Height - pad * 2);

                float ratioW = (float)boxW / image.Width;
                float ratioH = (float)boxH / image.Height;
                float ratio = Math.Min(ratioW, ratioH);

                int drawW = (int)(image.Width * ratio);
                int drawH = (int)(image.Height * ratio);
                int drawX = rect.X + (rect.Width - drawW) / 2;
                int drawY = rect.Y + (rect.Height - drawH) / 2;

                g.DrawImage(image, new Rectangle(drawX, drawY, drawW, drawH));
            }
        }

        private void DrawVictoryImage(Graphics g, VictoryBanner banner, Image img)
        {
            float alpha = Math.Max(0f, Math.Min(1f, banner.Alpha));
            if (alpha <= 0.01f) return;

            int w = Math.Max(400, this.ClientSize.Width);
            int h = Math.Max(300, this.ClientSize.Height);

            float maxBoxW = w * 0.46f * banner.Scale;
            float maxBoxH = h * 0.46f * banner.Scale;

            float ratioW = maxBoxW / img.Width;
            float ratioH = maxBoxH / img.Height;
            float ratio = Math.Min(ratioW, ratioH);

            int drawW = Math.Max(80, (int)(img.Width * ratio));
            int drawH = Math.Max(80, (int)(img.Height * ratio));
            int drawX = (w - drawW) / 2;
            int drawY = (h - drawH) / 2;

            ColorMatrix cm = new ColorMatrix
            {
                Matrix33 = alpha
            };

            using (ImageAttributes attrs = new ImageAttributes())
            {
                attrs.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                g.DrawImage(img, new Rectangle(drawX, drawY, drawW, drawH),
                    0, 0, img.Width, img.Height, GraphicsUnit.Pixel, attrs);
            }
        }

        private void DrawKidsBackground(Graphics g)
        {
            int w = Math.Max(500, this.ClientSize.Width);
            int h = Math.Max(400, this.ClientSize.Height);

            Rectangle fullRect = new Rectangle(0, 0, w, h);
            using (LinearGradientBrush skyBrush = new LinearGradientBrush(
                fullRect,
                Color.FromArgb(214, 240, 255),
                Color.FromArgb(255, 250, 226),
                LinearGradientMode.Vertical))
            {
                g.FillRectangle(skyBrush, fullRect);
            }

            float sunRadius = Math.Min(w, h) * 0.075f;
            float sunX = w - sunRadius * 1.9f;
            float sunY = sunRadius * 1.3f;

            using (SolidBrush haloBrush = new SolidBrush(Color.FromArgb(55, 255, 224, 102)))
            using (SolidBrush sunBrush = new SolidBrush(Color.FromArgb(190, 255, 214, 78)))
            {
                g.FillEllipse(haloBrush, sunX - sunRadius * 1.4f, sunY - sunRadius * 1.4f, sunRadius * 2.8f, sunRadius * 2.8f);
                g.FillEllipse(sunBrush, sunX - sunRadius, sunY - sunRadius, sunRadius * 2f, sunRadius * 2f);
            }

            DrawSoftCloud(g, w * 0.14f, h * 0.15f, Math.Max(0.75f, w / 1600f));
            DrawSoftCloud(g, w * 0.56f, h * 0.11f, Math.Max(0.65f, w / 1800f));

            float hillTopY = h * 0.84f;
            using (SolidBrush backHillBrush = new SolidBrush(Color.FromArgb(130, 178, 232, 168)))
            using (SolidBrush frontHillBrush = new SolidBrush(Color.FromArgb(165, 152, 220, 146)))
            {
                g.FillEllipse(backHillBrush, -w * 0.15f, hillTopY - h * 0.05f, w * 0.75f, h * 0.35f);
                g.FillEllipse(backHillBrush, w * 0.42f, hillTopY - h * 0.03f, w * 0.75f, h * 0.35f);
                g.FillEllipse(frontHillBrush, w * 0.08f, hillTopY + h * 0.02f, w * 0.95f, h * 0.32f);
            }
        }

        private static void DrawSoftCloud(Graphics g, float x, float y, float scale)
        {
            using (SolidBrush cloudBrush = new SolidBrush(Color.FromArgb(205, 255, 255, 255)))
            {
                g.FillEllipse(cloudBrush, x, y + 10f * scale, 52f * scale, 34f * scale);
                g.FillEllipse(cloudBrush, x + 22f * scale, y, 64f * scale, 46f * scale);
                g.FillEllipse(cloudBrush, x + 56f * scale, y + 8f * scale, 50f * scale, 36f * scale);
                g.FillRectangle(cloudBrush, x + 22f * scale, y + 20f * scale, 66f * scale, 24f * scale);
            }
        }

        private static void DrawPaperBird(Graphics g, PointF center, float wingPhase, float tiltAngle, float scale)
        {
            GraphicsState state = g.Save();
            try
            {
                g.TranslateTransform(center.X, center.Y);
                g.RotateTransform(tiltAngle);

                float flap = (float)Math.Sin(wingPhase) * 8f * scale;

                PointF nose = new PointF(28f * scale, 0f);
                PointF tail = new PointF(-24f * scale, 1f * scale);
                PointF bodyCrease = new PointF(-8f * scale, 5f * scale);

                PointF[] topWing =
                {
                    nose,
                    new PointF(-18f * scale, (-22f * scale) - flap),
                    new PointF(-14f * scale, (-2f * scale) - flap * 0.25f),
                    bodyCrease
                };

                PointF[] bottomWing =
                {
                    nose,
                    bodyCrease,
                    new PointF(-14f * scale, (4f * scale) + flap * 0.25f),
                    new PointF(-17f * scale, (21f * scale) + flap * 0.85f)
                };

                PointF[] body =
                {
                    nose,
                    bodyCrease,
                    tail
                };

                using (SolidBrush topWingBrush = new SolidBrush(Color.FromArgb(252, 255, 255, 255)))
                using (SolidBrush botWingBrush = new SolidBrush(Color.FromArgb(245, 186, 218, 248)))
                using (SolidBrush bodyBrush = new SolidBrush(Color.FromArgb(248, 215, 234, 250)))
                using (Pen outlinePen = new Pen(Color.FromArgb(24, 82, 156), 3.0f)
                {
                    LineJoin = LineJoin.Round
                })
                {
                    g.FillPolygon(botWingBrush, bottomWing);
                    g.DrawPolygon(outlinePen, bottomWing);

                    g.FillPolygon(topWingBrush, topWing);
                    g.DrawPolygon(outlinePen, topWing);

                    g.FillPolygon(bodyBrush, body);
                    g.DrawLine(outlinePen, nose, tail);
                }
            }
            finally
            {
                g.Restore(state);
            }
        }

        private void DrawExplosions(Graphics g)
        {
            foreach (var ex in _explosions)
            {
                int a = Math.Max(0, Math.Min(255, (int)(ex.Alpha * 255)));
                if (a <= 0) continue;

                float r = ex.Radius;
                RectangleF blastRect = new RectangleF(ex.CenterX - r, ex.CenterY - r, r * 2f, r * 2f);

                using (SolidBrush flashBrush = new SolidBrush(Color.FromArgb(a / 3, ex.Color.R, ex.Color.G, ex.Color.B)))
                using (Pen ringPen = new Pen(Color.FromArgb(a, ex.Color.R, ex.Color.G, ex.Color.B), 5f))
                {
                    g.FillEllipse(flashBrush, blastRect);
                    g.DrawEllipse(ringPen, blastRect);
                }

                float coreR = r * 0.45f;
                using (SolidBrush coreBrush = new SolidBrush(Color.FromArgb(a, 255, 245, 180)))
                {
                    g.FillEllipse(coreBrush, ex.CenterX - coreR, ex.CenterY - coreR, coreR * 2f, coreR * 2f);
                }

                foreach (var sp in ex.Sparks)
                {
                    if (sp.Radius <= 0.5f) continue;
                    using (SolidBrush sparkBrush = new SolidBrush(Color.FromArgb(a, sp.Color.R, sp.Color.G, sp.Color.B)))
                    {
                        g.FillEllipse(sparkBrush, sp.X - sp.Radius, sp.Y - sp.Radius, sp.Radius * 2f, sp.Radius * 2f);
                    }
                }
            }
        }

        private void DrawProgressCircles(Graphics g)
        {
            for (int i = 0; i < _circleBounds.Count && i < _circleStates.Length; i++)
            {
                RectangleF r = _circleBounds[i];
                int state = _circleStates[i];

                Color fillColor = state switch
                {
                    1 => Color.FromArgb(46, 196, 112),
                    2 => Color.FromArgb(232, 64, 74),
                    _ => Color.FromArgb(224, 231, 241)
                };

                Color borderColor = state switch
                {
                    1 => Color.FromArgb(24, 145, 78),
                    2 => Color.FromArgb(175, 34, 44),
                    _ => Color.FromArgb(150, 165, 185)
                };

                using (SolidBrush fillBrush = new SolidBrush(fillColor))
                using (Pen borderPen = new Pen(borderColor, 2.5f))
                {
                    g.FillEllipse(fillBrush, r);
                    g.DrawEllipse(borderPen, r);
                }
            }
        }

        private void DrawBigFeedback(Graphics g, BigFeedback fb)
        {
            int alpha = Math.Max(0, Math.Min(255, (int)(fb.Alpha * 255)));
            int boxSize = (int)(170 * fb.Scale);
            int x = (this.ClientSize.Width - boxSize) / 2;
            int y = (this.ClientSize.Height - boxSize) / 2;

            Rectangle rect = new Rectangle(x, y, boxSize, boxSize);
            using (GraphicsPath path = CreateRoundedRectangle(rect, 36))
            using (SolidBrush bgBrush = new SolidBrush(Color.FromArgb(alpha, fb.BgColor.R, fb.BgColor.G, fb.BgColor.B)))
            using (Pen borderPen = new Pen(Color.FromArgb(alpha, fb.Color.R, fb.Color.G, fb.Color.B), 7f))
            {
                g.FillPath(bgBrush, path);
                g.DrawPath(borderPen, path);
            }

            float fontSize = Math.Max(48f, 92f * fb.Scale);
            using (Font font = new Font("Segoe UI Symbol", fontSize, FontStyle.Bold))
            using (SolidBrush textBrush = new SolidBrush(Color.FromArgb(alpha, fb.Color.R, fb.Color.G, fb.Color.B)))
            {
                SizeF textSize = g.MeasureString(fb.Symbol, font);
                float tx = x + (boxSize - textSize.Width) / 2f;
                float ty = y + (boxSize - textSize.Height) / 2f;
                g.DrawString(fb.Symbol, font, textBrush, tx, ty);
            }
        }

        private static GraphicsPath CreateRoundedRectangle(Rectangle bounds, int radius)
        {
            int diameter = radius * 2;
            diameter = Math.Min(diameter, Math.Min(bounds.Width, bounds.Height));

            GraphicsPath path = new GraphicsPath();
            Rectangle arc = new Rectangle(bounds.X, bounds.Y, diameter, diameter);

            path.AddArc(arc, 180, 90);
            arc.X = bounds.Right - diameter;
            path.AddArc(arc, 270, 90);
            arc.Y = bounds.Bottom - diameter;
            path.AddArc(arc, 0, 90);
            arc.X = bounds.Left;
            path.AddArc(arc, 90, 90);

            path.CloseFigure();
            return path;
        }

        private async Task IncrementPlayCountAsync(string tableName, int id)
        {
            try
            {
                string sql = $"UPDATE {tableName} SET PlayCount = PlayCount + 1 WHERE Id = @Id";
                using (SqlConnection conn = new SqlConnection(_connectionString))
                using (SqlCommand cmd = new SqlCommand(sql, conn))
                {
                    cmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;
                    await conn.OpenAsync();
                    await cmd.ExecuteNonQueryAsync();
                }
            }
            catch
            {
                // Тоолуур шинэчлэхэд алдаа гарсан ч тоглоомыг зогсоохгүй
            }
        }

        private class InstrumentCard
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";
            public Image? InstrumentImage { get; set; }
            public byte[] SoundBytes { get; set; } = Array.Empty<byte>();
            public Color BaseColor { get; set; }
            public Rectangle BaseBounds { get; set; }
            public float CurrentScale { get; set; }
            public float TargetScale { get; set; }
            public float HighlightAlpha { get; set; }
            public DateTime LastPlayed { get; set; } = DateTime.MinValue;

            public Rectangle GetScaledBounds()
            {
                int newW = (int)(BaseBounds.Width * CurrentScale);
                int newH = (int)(BaseBounds.Height * CurrentScale);
                int newX = BaseBounds.X - (newW - BaseBounds.Width) / 2;
                int newY = BaseBounds.Y - (newH - BaseBounds.Height) / 2;
                return new Rectangle(newX, newY, newW, newH);
            }
        }

        private class FloatingEffect
        {
            public string Symbol { get; set; } = "♪";
            public float X { get; set; }
            public float Y { get; set; }
            public float Vx { get; set; }
            public float Vy { get; set; }
            public float FontSize { get; set; }
            public float Alpha { get; set; }
            public Color Color { get; set; }
        }

        private class Explosion
        {
            public float CenterX { get; set; }
            public float CenterY { get; set; }
            public float Radius { get; set; }
            public float MaxRadius { get; set; }
            public float Alpha { get; set; } = 1.0f;
            public Color Color { get; set; }
            public List<ExplosionSpark> Sparks { get; set; } = new List<ExplosionSpark>();
        }

        private class ExplosionSpark
        {
            public float X { get; set; }
            public float Y { get; set; }
            public float Vx { get; set; }
            public float Vy { get; set; }
            public float Radius { get; set; }
            public Color Color { get; set; }
        }

        private class BigFeedback
        {
            public string Symbol { get; set; } = "✓";
            public Color Color { get; set; }
            public Color BgColor { get; set; }
            public float Alpha { get; set; } = 1.0f;
            public float Scale { get; set; } = 1.0f;
            public int AgeTicks { get; set; } = 0;
        }

        private class VictoryBanner
        {
            public float Scale { get; set; } = 0.35f;
            public float Alpha { get; set; } = 1.0f;
            public int AgeTicks { get; set; } = 0;
        }
    }
}