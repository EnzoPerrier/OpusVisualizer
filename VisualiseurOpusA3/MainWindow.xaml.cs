using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using IOPath = System.IO.Path;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace VisualiseurOpusA3
{
    public partial class MainWindow : Window
    {
        // ── État projet ────────────────────────────────────────────────────
        private string projectPath = "";
        private string resourcesPath = "";
        private Dictionary<string, ScreenConfig> screens = new();
        private string currentScreenId = "";
        private Dictionary<string, bool> toggleStates = new();
        private Dictionary<string, string> memory = new();

        // Zones globales définies dans resources/application
        private Dictionary<string, Dictionary<string, string>> globalZones = new();

        // ── E/S matérielles (simulées) ─────────────────────────────────────
        private bool[] auxOutputs = new bool[6];
        private bool[] torOutputs = new bool[2];
        private bool[] inputs = new bool[3];

        // ── Mapping touches WPF → sections OPUS ───────────────────────────
        private static readonly Dictionary<string, string> KeyMap = new()
        {
            { "F1",           "key_f1"     },
            { "F2",           "key_f2"     },
            { "F3",           "key_f3"     },
            { "F4",           "key_f4"     },
            { "F5",           "key_f5"     },
            { "F6",           "key_f6"     },
            { "F7",           "key_f7"     },
            { "F8",           "key_f8"     },
            { "HOME",         "key_home"   },
            { "ESC",          "key_escape" },
            { "ENCODER_LEFT", "key_enco_l" },
            { "ENCODER_RIGHT","key_enco_r" },
            { "ENCODER_PUSH", "key_enco_p" },
        };

        // ── Mapping boutons physiques F1-F8 → zones OPUS left/right ───────
        private static readonly Dictionary<string, string> ZoneButtonMap = new()
        {
            { "left_1",  "F1" }, { "left_2",  "F2" },
            { "left_3",  "F3" }, { "left_4",  "F4" },
            { "right_1", "F5" }, { "right_2", "F6" },
            { "right_3", "F7" }, { "right_4", "F8" },
        };

        // ──────────────────────────────────────────────────────────────────
        public MainWindow()
        {
            InitializeComponent();
            LogMessage("╔════════════════════════════════════════╗");
            LogMessage("║   SIMULATEUR OPUS A3/A6 - v1.0        ║");
            LogMessage("╚════════════════════════════════════════╝");
            LogMessage("→ Charger un dossier projet pour commencer");
        }

        // ══════════════════════════════════════════════════════════════════
        //  CHARGEMENT PROJET
        // ══════════════════════════════════════════════════════════════════

        private void LoadProject_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Sélectionner n'importe quel fichier dans le dossier projet OPUS",
                Filter = "Tous les fichiers|*.*",
                CheckFileExists = false,
                CheckPathExists = true,
                FileName = "Sélectionner ce dossier"
            };

            if (dialog.ShowDialog() != true) return;

            string selected = System.IO.Path.GetDirectoryName(dialog.FileName);
            projectPath = FindProjectRoot(selected);

            if (projectPath == null)
            {
                MessageBox.Show(
                    "Dossier 'resources/screens' introuvable.\n\nNaviguez dans ou près du dossier racine du projet OPUS.",
                    "Erreur", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            LoadProject();
        }

        private string FindProjectRoot(string startDir)
        {
            string dir = startDir;
            for (int i = 0; i < 5; i++)
            {
                if (dir == null) break;
                string res = IOPath.Combine(dir, "resources");
                if (Directory.Exists(IOPath.Combine(res, "screens")))
                { resourcesPath = res; return dir; }

                string res2 = IOPath.Combine(dir, "opt", "ttsys", "resources");
                if (Directory.Exists(IOPath.Combine(res2, "screens")))
                { resourcesPath = res2; return dir; }

                dir = IOPath.GetDirectoryName(dir);
            }
            return null;
        }

        private void LoadProject()
        {
            LogMessage("");
            LogMessage($"═══ CHARGEMENT PROJET ═══");
            LogMessage($"📁 {projectPath}");

            txtProjectPath.Text = projectPath;
            screens.Clear();
            toggleStates.Clear();
            memory.Clear();
            cboScreens.Items.Clear();

            string screensPath = IOPath.Combine(resourcesPath, "screens");

            var screenFiles = Directory.GetFiles(screensPath)
                .Where(f => {
                    string ext = IOPath.GetExtension(f).ToLower();
                    return ext != ".png" && ext != ".jpg" && ext != ".bak";
                })
                .OrderBy(f => f)
                .ToList();

            LogMessage($"→ {screenFiles.Count} fichiers screens");

            foreach (var file in screenFiles)
            {
                string name = IOPath.GetFileName(file);
                try
                {
                    var config = ParseScreen(file);
                    screens[name] = config;
                    cboScreens.Items.Add(name);
                    LogMessage($"  ✓ {name} ({config.Zones.Count} zones)");
                }
                catch (Exception ex)
                {
                    LogMessage($"  ✗ {name}: {ex.Message}");
                }
            }

            string imgPath = IOPath.Combine(resourcesPath, "img");
            if (Directory.Exists(imgPath))
            {
                int n = Directory.GetFiles(imgPath, "*.png", SearchOption.AllDirectories).Length;
                LogMessage($"→ {n} images PNG");
            }

            // Charger les définitions globales depuis resources/application
            LoadApplicationFile();

            // Démarrer sur l'écran 1 (screen 0 est un init virtuel)
            string start = screens.ContainsKey("1") ? "1"
                         : screens.ContainsKey("0") ? "0"
                         : screens.Keys.OrderBy(k => k).FirstOrDefault();

            if (start != null)
            {
                cboScreens.SelectedItem = start;
                LoadScreen(start);
            }

            UpdateSystemState();
            LogMessage($"✓ {screens.Count} écrans chargés");
        }

        private void LoadApplicationFile()
        {
            globalZones.Clear();
            string appFile = IOPath.Combine(resourcesPath, "application");
            if (!File.Exists(appFile)) { LogMessage("⚠ Fichier application non trouvé"); return; }

            var cfg = ParseScreen(appFile);
            foreach (var kv in cfg.Zones)
            {
                string key = kv.Key;
                // Normaliser: enlever préfixe "zone:" pour lookup uniforme
                string zoneName = kv.Value.GetValueOrDefault("_name", key);
                globalZones[zoneName] = kv.Value;
                // Aussi stocker avec clé brute
                globalZones[key] = kv.Value;
            }
            LogMessage($"→ {globalZones.Count / 2} définitions globales chargées");
        }

        /// <summary>
        /// Fusionne les propriétés d'une zone locale avec sa définition globale.
        /// Les valeurs locales ont priorité.
        /// </summary>
        private Dictionary<string, string> MergeWithGlobal(Dictionary<string, string> local)
        {
            string zoneName = local.GetValueOrDefault("_name", "");
            string sectionKey = local.GetValueOrDefault("_section", "");

            Dictionary<string, string> global = null;
            if (!string.IsNullOrEmpty(zoneName) && globalZones.TryGetValue(zoneName, out var g1))
                global = g1;
            else if (!string.IsNullOrEmpty(sectionKey) && globalZones.TryGetValue(sectionKey, out var g2))
                global = g2;

            if (global == null) return local;

            // Créer un nouveau dict: global d'abord, puis local par-dessus
            var merged = new Dictionary<string, string>(global);
            foreach (var kv in local)
                merged[kv.Key] = kv.Value; // local écrase global
            return merged;
        }

        // ══════════════════════════════════════════════════════════════════
        //  PARSING FICHIER SCREEN
        // ══════════════════════════════════════════════════════════════════

        private ScreenConfig ParseScreen(string filePath)
        {
            var config = new ScreenConfig { Id = IOPath.GetFileName(filePath) };
            var rawLines = File.ReadAllLines(filePath);
            var lines = ResolveIncludes(rawLines, filePath);

            string currentSection = null;
            Dictionary<string, string> currentZone = null;

            void SaveCurrent()
            {
                if (currentZone != null && currentSection != null)
                    config.Zones[currentSection] = currentZone;
            }

            foreach (var rawLine in lines)
            {
                string line = rawLine.Trim();
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith(";")) continue;

                // init= sur la première ligne (hors section)
                if (line.StartsWith("init=") && currentSection == null)
                {
                    config.InitActions = line.Substring(5).Trim();
                    continue;
                }

                // Nouvelle section [xxx]
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    SaveCurrent();
                    currentSection = line.Substring(1, line.Length - 2).Trim();
                    currentZone = new Dictionary<string, string>();

                    if (currentSection.StartsWith("zone:"))
                        currentZone["_name"] = currentSection.Substring(5);
                    else if (currentSection.StartsWith("event:"))
                        currentZone["_name"] = currentSection.Substring(6);
                    else
                        currentZone["_name"] = currentSection;

                    currentZone["_section"] = currentSection;
                    continue;
                }

                // Propriété clé=valeur
                if (line.Contains("=") && currentZone != null)
                {
                    int idx = line.IndexOf('=');
                    string key = line.Substring(0, idx).Trim();
                    string value = line.Substring(idx + 1).Trim();

                    // Les value: multiples → clé unique
                    if (key == "value" || key.StartsWith("value:"))
                    {
                        string vkey = key;
                        int n = 0;
                        while (currentZone.ContainsKey(vkey))
                            vkey = $"{key}_{++n}";
                        currentZone[vkey] = value;
                    }
                    else
                    {
                        currentZone[key] = value;
                    }
                }
            }

            SaveCurrent();
            return config;
        }

        private List<string> ResolveIncludes(string[] lines, string filePath)
        {
            var result = new List<string>();
            string screensDir = IOPath.Combine(resourcesPath, "screens");

            foreach (var line in lines)
            {
                string t = line.Trim();
                if (t.StartsWith("include="))
                {
                    string inc = t.Substring(8).Trim();
                    string incPath = IOPath.Combine(screensDir, inc);
                    if (File.Exists(incPath))
                    {
                        result.AddRange(File.ReadAllLines(incPath));
                        LogMessage($"  ↳ include: {inc}");
                    }
                    else LogMessage($"  ⚠ include manquant: {inc}");
                }
                else result.Add(line);
            }
            return result;
        }

        // ══════════════════════════════════════════════════════════════════
        //  CHARGEMENT ET RENDU D'UN ÉCRAN
        // ══════════════════════════════════════════════════════════════════

        private void LoadScreen(string screenId)
        {
            if (!screens.ContainsKey(screenId))
            { LogMessage($"⚠ Écran '{screenId}' introuvable"); return; }

            currentScreenId = screenId;
            canvasOpus.Children.Clear();
            txtErrorOverlay.Visibility = Visibility.Collapsed;
            txtHeaderInfo.Text = $"ÉCRAN OPUS — {screenId}";

            LogMessage("");
            LogMessage($"═══ ÉCRAN: {screenId} ═══");

            var screen = screens[screenId];

            // Fond noir
            var bgRect = new Rectangle { Width = 480, Height = 272, Fill = Brushes.Black };
            Canvas.SetLeft(bgRect, 0); Canvas.SetTop(bgRect, 0);
            Panel.SetZIndex(bgRect, -100);
            canvasOpus.Children.Add(bgRect);

            // Image de fond
            RenderBackground(screen);

            // Zones visuelles
            int rendered = 0;
            foreach (var kv in screen.Zones)
            {
                string section = kv.Key;
                var zone = kv.Value;

                if (section.StartsWith("event:")) continue;

                string type = zone.GetValueOrDefault("type", "");

                // Fusionner avec global pour vérifier si une pos existe
                var merged = MergeWithGlobal(zone);
                string pos = merged.GetValueOrDefault("pos", "");

                // Screen-only, events, virtuels sans pos → pas de rendu canvas
                if (type == "Screen" || string.IsNullOrEmpty(pos)) continue;

                try { RenderZone(zone); rendered++; }
                catch (Exception ex) { LogMessage($"  ✗ {section}: {ex.Message}"); }
            }

            LogMessage($"  → {rendered} zones dans le canvas");

            // Boutons physiques
            UpdatePhysicalButtons(screen);

            // Init
            if (!string.IsNullOrEmpty(screen.InitActions))
            {
                LogMessage($"  ⚙ Init: {screen.InitActions}");
                ExecuteActions(screen.InitActions);
            }

            UpdateSystemState();
        }

        private void RenderBackground(ScreenConfig screen)
        {
            Dictionary<string, string> bgZone = null;
            foreach (var key in new[] { "background", "zone:background" })
                if (screen.Zones.TryGetValue(key, out bgZone)) break;

            // Par défaut, chercher background.png
            string imgName = "background.png";
            if (bgZone != null)
            {
                imgName = bgZone.GetValueOrDefault("image:background", "")
                    .OrIfEmpty(bgZone.GetValueOrDefault("image:on", ""))
                    .OrIfEmpty(bgZone.GetValueOrDefault("image", ""))
                    .OrIfEmpty("background.png");
            }

            var img = LoadImage(imgName);
            if (img != null)
            {
                img.Width = 480; img.Height = 272;
                img.Stretch = Stretch.Fill;
                Canvas.SetLeft(img, 0); Canvas.SetTop(img, 0);
                Panel.SetZIndex(img, -99);
                canvasOpus.Children.Add(img);
                LogMessage($"  🖼 background: {imgName}");
            }
            else LogMessage($"  ⚠ background non trouvé: {imgName}");
        }

        private void RenderZone(Dictionary<string, string> zone)
        {
            // Fusionner avec définitions globales (application) — local prime
            zone = MergeWithGlobal(zone);

            string zoneName = zone.GetValueOrDefault("_name", "?");
            string type = zone.GetValueOrDefault("type", "Image");
            string posStr = zone.GetValueOrDefault("pos", "");
            string sizeStr = zone.GetValueOrDefault("size", "");

            var (x, y) = ParseCoord(posStr);
            var (w, h) = ParseCoord(sizeStr);
            // Taille par défaut calculée depuis la position dans le canvas 480x272
            if (w <= 0) w = (x <= 5) ? 80 : (480 - x);
            if (h <= 0) h = (y == 0 || y == 68 || y == 136 || y == 204) ? 68 : (272 - y);
            if (w < 4) w = 4;
            if (h < 4) h = 4;

            FrameworkElement el = type switch
            {
                "Image" => CreateImageZone(zone, zoneName, w, h),
                "Toggle" => CreateToggleZone(zone, zoneName, w, h),
                "Action" => CreateActionZone(zone, zoneName, w, h),
                "ErrorMsg" => CreateErrorMsgZone(zone, zoneName, w, h),
                _ => CreateImageZone(zone, zoneName, w, h),
            };

            if (el == null) return;
            Canvas.SetLeft(el, x);
            Canvas.SetTop(el, y);
            el.Tag = zone;
            canvasOpus.Children.Add(el);
            LogMessage($"  ✓ [{type}] {zoneName} ({x},{y}) {w}×{h}");
        }

        private FrameworkElement CreateImageZone(Dictionary<string, string> zone, string zoneName, double w, double h)
        {
            string imgVal = zone.GetValueOrDefault("image", "");
            string imgName = zone.GetValueOrDefault("image:on", "");
            // image=on signifie "utiliser image:on=", pas chercher un fichier "on"
            if (string.IsNullOrEmpty(imgName) && imgVal != "on" && imgVal != "off"
                && imgVal != "up" && imgVal != "down" && imgVal != "usb")
                imgName = imgVal;

            var grid = new Grid { Width = w, Height = h };
            grid.Tag = zone;

            var img = LoadImage(imgName);
            if (img != null)
            {
                img.Width = w;
                img.Height = h;
                img.Stretch = Stretch.Fill;
                grid.Children.Add(img);
            }
            else if (!string.IsNullOrEmpty(imgName))
            {
                grid.Children.Add(MakeDebugRect(w, h, imgName));
            }

            // Zone texte (messages, lum info, etc.)
            if (zone.ContainsKey("message") || zone.ContainsKey("style"))
            {
                var tb = CreateStyledTextBlock(zone, w, h);
                tb.Tag = zone;
                grid.Children.Add(tb);
            }

            return grid;
        }

        private FrameworkElement CreateToggleZone(Dictionary<string, string> zone, string zoneName, double w, double h)
        {
            string imgOff = zone.GetValueOrDefault("image:off", "")
                .OrIfEmpty(zone.GetValueOrDefault("image", ""));
            if (imgOff == "off") imgOff = "";

            var border = new Border
            {
                Width = w,
                Height = h,
                BorderBrush = Brushes.Orange,
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(3),
                Cursor = Cursors.Hand
            };
            border.Tag = zone;

            var img = LoadImage(imgOff);
            if (img != null)
            {
                img.Width = w; img.Height = h; img.Stretch = Stretch.Fill;
                border.Child = img;
            }
            else
            {
                border.Background = new SolidColorBrush(Color.FromRgb(60, 60, 80));
                border.Child = new TextBlock
                {
                    Text = zoneName,
                    Foreground = Brushes.White,
                    FontSize = 9,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center
                };
                if (!string.IsNullOrEmpty(imgOff)) LogMessage($"    ⚠ Image manquante: {imgOff}");
            }

            border.MouseDown += (s, ev) => HandleZoneClick(zone, zoneName);
            return border;
        }

        private FrameworkElement CreateActionZone(Dictionary<string, string> zone, string zoneName, double w, double h)
        {
            // Chercher la première image disponible
            string imgName = "";
            foreach (var kv in zone)
                if (kv.Key.StartsWith("image:") && !string.IsNullOrEmpty(kv.Value)
                    && kv.Value != "on" && kv.Value != "off" && kv.Value != "up"
                    && kv.Value != "down" && kv.Value != "usb")
                { imgName = kv.Value; break; }
            if (string.IsNullOrEmpty(imgName))
                imgName = zone.GetValueOrDefault("image", "");

            var border = new Border
            {
                Width = w,
                Height = h,
                BorderBrush = Brushes.Cyan,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Cursor = Cursors.Hand
            };
            border.Tag = zone;

            var img = LoadImage(imgName);
            if (img != null)
            {
                img.Width = w; img.Height = h; img.Stretch = Stretch.Fill;
                border.Child = img;
            }
            else
            {
                border.Background = new SolidColorBrush(Color.FromRgb(40, 60, 80));
                border.Child = new TextBlock
                {
                    Text = zoneName,
                    Foreground = Brushes.Cyan,
                    FontSize = 9,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center
                };
            }

            border.MouseDown += (s, ev) =>
            {
                string action = zone.GetValueOrDefault("action", "");
                if (!string.IsNullOrEmpty(action)) { LogMessage($"▶ Action: {zoneName}"); ExecuteActions(action); }
                string target = zone.GetValueOrDefault("target", "");
                if (!string.IsNullOrEmpty(target)) LoadScreen(target);
            };
            return border;
        }

        private FrameworkElement CreateErrorMsgZone(Dictionary<string, string> zone, string zoneName, double w, double h)
        {
            var tb = CreateStyledTextBlock(zone, w, h);
            tb.Tag = zone;
            tb.Text = "";
            return tb;
        }

        private TextBlock CreateStyledTextBlock(Dictionary<string, string> zone, double w, double h)
        {
            var tb = new TextBlock
            {
                Width = w,
                Height = h,
                Text = "",
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Foreground = Brushes.White,
                FontSize = 12
            };

            string style = zone.GetValueOrDefault("style", "");
            foreach (var part in style.Split('|'))
            {
                var kv = part.Split(new[] { ':' }, 2);
                if (kv.Length < 2) continue;
                switch (kv[0].Trim())
                {
                    case "color":
                        try { tb.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(kv[1].Trim())); } catch { }
                        break;
                    case "font-size":
                        if (double.TryParse(kv[1].Replace("px", "").Replace("pt", "").Trim(), out double fs))
                            tb.FontSize = fs;
                        break;
                    case "background-color":
                        try { tb.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(kv[1].Trim())); } catch { }
                        break;
                }
            }
            return tb;
        }

        private UIElement MakeDebugRect(double w, double h, string imgName)
        {
            var g = new Grid { Width = w, Height = h };
            g.Children.Add(new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(80, 50, 50, 150)),
                Stroke = Brushes.DodgerBlue,
                StrokeThickness = 1
            });
            g.Children.Add(new TextBlock
            {
                Text = $"IMG?\n{IOPath.GetFileNameWithoutExtension(imgName)}",
                Foreground = Brushes.Cyan,
                FontSize = 7,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
            return g;
        }

        // ══════════════════════════════════════════════════════════════════
        //  BOUTONS PHYSIQUES F1-F8
        // ══════════════════════════════════════════════════════════════════

        private void UpdatePhysicalButtons(ScreenConfig screen)
        {
            var ledMap = new Dictionary<string, Ellipse>
            {
                {"F1",ledF1},{"F2",ledF2},{"F3",ledF3},{"F4",ledF4},
                {"F5",null },{"F6",null },{"F7",null },{"F8",ledF8}
            };
            var lblMap = new Dictionary<string, TextBlock>
            {
                {"F1",lblF1},{"F2",lblF2},{"F3",lblF3},{"F4",lblF4},
                {"F5",lblF5},{"F6",lblF6},{"F7",lblF7},{"F8",lblF8}
            };

            // Reset
            foreach (var fn in lblMap.Keys)
            {
                lblMap[fn].Text = fn;
                if (ledMap[fn] != null) SetLed(ledMap[fn], false);
            }

            // Mettre à jour le label et la LED selon la zone associée
            foreach (var kv in ZoneButtonMap)
            {
                string zoneName = kv.Key;
                string fKey = kv.Value;

                var zone = FindZone(screen, zoneName);
                if (zone == null) continue;

                // Label depuis le nom de l'image off
                string imgOff = zone.GetValueOrDefault("image:off", "")
                    .OrIfEmpty(zone.GetValueOrDefault("image", ""));
                if (imgOff == "off" || imgOff == "on") imgOff = "";
                if (!string.IsNullOrEmpty(imgOff))
                    lblMap[fKey].Text = FormatLabel(imgOff);

                // LED allumée = touche active sur cet écran
                if (ledMap[fKey] != null) SetLed(ledMap[fKey], true);
            }
        }

        private Dictionary<string, string> FindZone(ScreenConfig screen, string zoneName)
        {
            if (screen.Zones.TryGetValue($"zone:{zoneName}", out var z1)) return z1;
            if (screen.Zones.TryGetValue(zoneName, out var z2)) return z2;
            return null;
        }

        private string FormatLabel(string imgPath)
        {
            string name = IOPath.GetFileNameWithoutExtension(imgPath);
            foreach (var pfx in new[] {
                "L2_480X272_","L1_480X272_","L_480X272_",
                "R3_480X272_","R_480X272_","R3_","L_","R_" })
            {
                if (name.StartsWith(pfx, StringComparison.OrdinalIgnoreCase))
                { name = name.Substring(pfx.Length); break; }
            }
            name = name.Replace("_", " ").Trim();
            if (name.Length > 14) name = name.Substring(0, 14);
            return name.ToUpper();
        }

        // ══════════════════════════════════════════════════════════════════
        //  GESTION DES CLICS ET TOUCHES
        // ══════════════════════════════════════════════════════════════════

        private void PhysicalButton_Click(object sender, RoutedEventArgs e)
        {
            string tag = (sender as FrameworkElement)?.Tag?.ToString() ?? "";
            HandlePhysicalKey(tag);
        }

        private void PhysicalButton_Click(object sender, MouseButtonEventArgs e)
        {
            string tag = (sender as FrameworkElement)?.Tag?.ToString() ?? "";
            HandlePhysicalKey(tag);
        }

        private void HandlePhysicalKey(string wpfTag)
        {
            if (string.IsNullOrEmpty(wpfTag)) return;
            LogMessage($"⌨ {wpfTag}");
            if (!screens.ContainsKey(currentScreenId)) return;
            var screen = screens[currentScreenId];

            // 1. Chercher section key_xxx
            if (KeyMap.TryGetValue(wpfTag, out string keySection)
                && screen.Zones.TryGetValue(keySection, out var keyZone))
            {
                LogMessage($"  → [{keySection}]");
                string action = keyZone.GetValueOrDefault("action", "");
                string target = keyZone.GetValueOrDefault("target", "");
                if (!string.IsNullOrEmpty(action)) ExecuteActions(action);
                if (!string.IsNullOrEmpty(target)) LoadScreen(target);
                return;
            }

            // 2. Chercher la zone left_x / right_x associée au bouton
            string zoneName = ZoneButtonMap.FirstOrDefault(kv => kv.Value == wpfTag).Key;
            if (zoneName != null)
            {
                var zone = FindZone(screen, zoneName);
                if (zone != null) { HandleZoneClick(zone, zoneName); return; }
            }

            LogMessage($"  ⚠ Aucune action pour {wpfTag}");
        }

        private void HandleZoneClick(Dictionary<string, string> zone, string zoneName)
        {
            string type = zone.GetValueOrDefault("type", "");
            LogMessage($"▶ {zoneName} [{type}]");

            if (type == "Toggle")
            {
                bool current = toggleStates.GetValueOrDefault(zoneName, false);
                bool next = !current;
                toggleStates[zoneName] = next;

                string actionKey = next ? "toggle_on" : "toggle_off";
                string actions = zone.GetValueOrDefault(actionKey, "");
                if (!string.IsNullOrEmpty(actions)) ExecuteActions(actions);

                SwapToggleImage(zone, zoneName, next);
            }
            else if (type == "Action")
            {
                string action = zone.GetValueOrDefault("action", "");
                if (!string.IsNullOrEmpty(action)) ExecuteActions(action);
                string target = zone.GetValueOrDefault("target", "");
                if (!string.IsNullOrEmpty(target)) LoadScreen(target);
            }
        }

        private void SwapToggleImage(Dictionary<string, string> zone, string zoneName, bool isOn)
        {
            string imgKey = isOn ? "image:on" : "image:off";
            string imgName = zone.GetValueOrDefault(imgKey, "");
            if (imgName == "on" || imgName == "off") imgName = "";

            foreach (UIElement child in canvasOpus.Children)
            {
                if (child is Border brd && brd.Tag is Dictionary<string, string> z
                    && z.GetValueOrDefault("_name", "") == zoneName)
                {
                    brd.BorderBrush = isOn ? Brushes.Lime : Brushes.Orange;
                    if (!string.IsNullOrEmpty(imgName))
                    {
                        var img = LoadImage(imgName);
                        if (img != null)
                        {
                            if (!double.IsNaN(brd.Width)) img.Width = brd.Width;
                            if (!double.IsNaN(brd.Height)) img.Height = brd.Height;
                            img.Stretch = Stretch.Fill;
                            brd.Child = img;
                        }
                    }
                    else
                        brd.Visibility = isOn ? Visibility.Visible : Visibility.Collapsed;
                    return;
                }
            }
        }

        // ══════════════════════════════════════════════════════════════════
        //  EXÉCUTION DES ACTIONS
        // ══════════════════════════════════════════════════════════════════

        private void ExecuteActions(string actionString)
        {
            if (string.IsNullOrEmpty(actionString)) return;
            string cleaned = actionString.TrimStart('@');

            // Découper par | en respectant les mem.store qui stockent des actions
            // Format mem.store: "mem.store VAR @cmd1|cmd2" → VAR="@cmd1|cmd2" (tout ce qui suit le 2e token)
            var cmds = SplitActions(cleaned);
            foreach (var cmd in cmds)
            {
                string c = cmd.Trim().TrimStart('@');
                if (!string.IsNullOrEmpty(c)) ExecuteOneAction(c);
            }
        }

        /// <summary>
        /// Découpe une chaîne d'actions par | en protégeant les mem.store VAR @val|val...
        /// Dans OPUS, mem.store VAR suivi d'un @ introduit une sous-chaîne d'actions
        /// qui s'arrête au prochain | non précédé de @
        /// En pratique: on découpe naïvement sur | mais mem.store récupère TOUT
        /// ce qui suit jusqu'au prochain token non-action (pas de @).
        /// Approche simple: on découpe sur | puis on recolle les fragments
        /// qui appartiennent à un mem.store.
        /// </summary>
        private static List<string> SplitActions(string s)
        {
            var result = new List<string>();
            var parts = s.Split('|');
            int i = 0;
            while (i < parts.Length)
            {
                string part = parts[i].Trim().TrimStart('@');
                // mem.store VAR @actions... : les fragments suivants commençant par @
                // font partie de la valeur stockée
                if (part.StartsWith("mem.store "))
                {
                    // Collecter les fragments suivants qui commencent par @ (suite de la valeur)
                    // mais uniquement jusqu'au prochain fragment qui n'est PAS une sous-action
                    // En réalité dans OPUS, la valeur du mem.store est tout ce qui suit le nom de variable
                    // sur la même "commande" — le | suivant commence une nouvelle commande
                    // SAUF si le fragment suivant commence par @ (c'est la suite de la valeur)
                    // Ex: "mem.store F @left_3.image file.png" → valeur = "@left_3.image file.png"
                    // Le @ dans la valeur est partie de la commande stockée
                    result.Add(part);
                    i++;
                }
                else
                {
                    result.Add(part);
                    i++;
                }
            }
            return result;
        }

        private void ExecuteOneAction(string cmd)
        {
            LogMessage($"    → {cmd}");

            // screen.change <id>
            if (cmd.StartsWith("screen.change "))
            { LoadScreen(cmd.Substring(14).Trim()); return; }

            // <zone>.text <texte>
            if (cmd.Contains(".text "))
            {
                var p = cmd.Split(new[] { ".text " }, 2, StringSplitOptions.None);
                UpdateZoneText(p[0].Trim(), p[1].Trim()); return;
            }
            // <zone>.text (vide)
            if (cmd.EndsWith(".text"))
            { UpdateZoneText(cmd.Substring(0, cmd.Length - 5).Trim(), ""); return; }

            // <zone>.image on|off
            if (cmd.Contains(".image "))
            {
                var p = cmd.Split(new[] { ".image " }, 2, StringSplitOptions.None);
                UpdateZoneImage(p[0].Trim(), p[1].Trim()); return;
            }
            // <zone>.image (vide)
            if (cmd.EndsWith(".image"))
            { UpdateZoneImage(cmd.Substring(0, cmd.Length - 6).Trim(), "off"); return; }

            // <zone>.state on|off
            if (cmd.Contains(".state "))
            {
                var p = cmd.Split(new[] { ".state " }, 2, StringSplitOptions.None);
                string zn = p[0].Trim(); bool isOn = p[1].Trim() == "on";
                toggleStates[zn] = isOn;
                UpdateZoneStateVisual(zn, isOn);
                LogMessage($"      [STATE] {zn} → {(isOn ? "ON" : "OFF")}");
                return;
            }

            // <zone>.style <props>
            if (cmd.Contains(".style "))
            {
                var p = cmd.Split(new[] { ".style " }, 2, StringSplitOptions.None);
                UpdateZoneStyle(p[0].Trim(), p[1].Trim()); return;
            }

            // <zone>.animation <path>
            if (cmd.Contains(".animation ") && !cmd.Contains("_stop"))
            {
                var p = cmd.Split(new[] { ".animation " }, 2, StringSplitOptions.None);
                StartAnimation(p[0].Trim(), p[1].Trim()); return;
            }
            if (cmd.Contains(".animation_stop")) { LogMessage($"      [ANIM STOP]"); return; }

            // cpu.aux_on/off/clig <n>
            if (cmd.StartsWith("cpu.aux_on ") && int.TryParse(cmd.Substring(11).Trim(), out int an1) && an1 >= 1 && an1 <= 6)
            { auxOutputs[an1 - 1] = true; UpdateIOLeds(); LogMessage($"      🔌 AUX{an1} ON"); return; }
            if (cmd.StartsWith("cpu.aux_off ") && int.TryParse(cmd.Substring(12).Trim(), out int an2) && an2 >= 1 && an2 <= 6)
            { auxOutputs[an2 - 1] = false; UpdateIOLeds(); LogMessage($"      🔌 AUX{an2} OFF"); return; }
            if (cmd.StartsWith("cpu.aux_clig ") && int.TryParse(cmd.Substring(13).Trim(), out int an3) && an3 >= 1 && an3 <= 6)
            { auxOutputs[an3 - 1] = true; UpdateIOLeds(); LogMessage($"      ⚡ AUX{an3} CLIG"); return; }

            // cpu.tor_on/off <n>
            if (cmd.StartsWith("cpu.tor_on ") && int.TryParse(cmd.Substring(11).Trim(), out int tn1) && tn1 >= 1 && tn1 <= 2)
            { torOutputs[tn1 - 1] = true; UpdateIOLeds(); return; }
            if (cmd.StartsWith("cpu.tor_off ") && int.TryParse(cmd.Substring(12).Trim(), out int tn2) && tn2 >= 1 && tn2 <= 2)
            { torOutputs[tn2 - 1] = false; UpdateIOLeds(); return; }

            // mem.store <var> [@actions]
            if (cmd.StartsWith("mem.store "))
            {
                var rest = cmd.Substring(10).Trim().Split(new[] { ' ' }, 2);
                string varName = rest[0];
                // La valeur peut être vide (effacer) ou "@cmd1|cmd2|..."
                string stored = rest.Length > 1 ? rest[1] : "";
                memory[varName] = stored;
                LogMessage($"      💾 mem[{varName}]=\"{stored}\""); return;
            }
            if (cmd.StartsWith("mem.execute "))
            {
                string varName = cmd.Substring(12).Trim();
                if (memory.TryGetValue(varName, out string stored) && !string.IsNullOrEmpty(stored))
                { LogMessage($"      💾 mem.execute [{varName}]"); ExecuteActions(stored); }
                return;
            }

            // Commandes non simulées (message, cpu.modbus, script, etc.)
            if (cmd.StartsWith("message.") || cmd.StartsWith("cpu.") ||
                cmd.StartsWith("script.") || cmd.StartsWith("file.") ||
                cmd.StartsWith("bt_virtu") || cmd.StartsWith("mem."))
            { LogMessage($"      [SYS] {cmd}"); return; }

            LogMessage($"      [?] {cmd}");
        }

        // ══════════════════════════════════════════════════════════════════
        //  MISE À JOUR DES ZONES CANVAS
        // ══════════════════════════════════════════════════════════════════

        private void UpdateZoneText(string zoneName, string text)
        {
            bool found = false;
            foreach (UIElement child in canvasOpus.Children)
            {
                TextBlock tb = null;
                if (child is Grid g && g.Tag is Dictionary<string, string> gz
                    && gz.GetValueOrDefault("_name", "") == zoneName)
                    tb = g.Children.OfType<TextBlock>().FirstOrDefault();
                else if (child is TextBlock t && t.Tag is Dictionary<string, string> tz
                    && tz.GetValueOrDefault("_name", "") == zoneName)
                    tb = t;

                if (tb == null) continue;
                found = true;
                tb.Text = text;
                if (text.Contains("DEFAUT"))
                { txtErrorOverlay.Text = text; txtErrorOverlay.Visibility = Visibility.Visible; }
                else if (string.IsNullOrEmpty(text))
                    txtErrorOverlay.Visibility = Visibility.Collapsed;
                LogMessage($"      [TEXT] {zoneName}=\"{text}\"");
                break;
            }
            if (!found) LogMessage($"      ⚠ zone texte '{zoneName}' non trouvée");
        }

        private void UpdateZoneImage(string zoneName, string state)
        {
            bool found = false;
            foreach (UIElement child in canvasOpus.Children)
            {
                if (child is FrameworkElement fe && fe.Tag is Dictionary<string, string> zone
                    && zone.GetValueOrDefault("_name", "") == zoneName)
                {
                    found = true;
                    bool show = state == "on" || state == "show";
                    bool hide = state == "off" || state == "hide" || string.IsNullOrEmpty(state);

                    string imgName = "";
                    if (!show && !hide)
                    {
                        // state contient directement un chemin d'image (ex: "pmv/pmv_eteint.png")
                        imgName = state;
                        show = true;
                    }
                    else
                    {
                        string imgKey = show ? "image:on" : "image:off";
                        imgName = zone.GetValueOrDefault(imgKey, "");
                        if (imgName == "on" || imgName == "off") imgName = "";
                    }

                    if (!string.IsNullOrEmpty(imgName))
                    {
                        var img = LoadImage(imgName);
                        if (img != null)
                        {
                            if (fe is Border brd2)
                            {
                                if (!double.IsNaN(brd2.Width)) img.Width = brd2.Width;
                                if (!double.IsNaN(brd2.Height)) img.Height = brd2.Height;
                                img.Stretch = Stretch.Fill;
                                brd2.Child = img;
                            }
                            else if (fe is Grid gr)
                            {
                                if (!double.IsNaN(gr.Width)) img.Width = gr.Width;
                                if (!double.IsNaN(gr.Height)) img.Height = gr.Height;
                                img.Stretch = Stretch.Fill;
                                var oldImg = gr.Children.OfType<Image>().FirstOrDefault();
                                if (oldImg != null) gr.Children.Remove(oldImg);
                                gr.Children.Insert(0, img);
                            }
                        }
                    }

                    if (hide && string.IsNullOrEmpty(imgName))
                        fe.Visibility = Visibility.Collapsed;
                    else
                        fe.Visibility = Visibility.Visible;

                    LogMessage($"      [IMG] {zoneName} → {state}");
                    break;
                }
            }
            if (!found) LogMessage($"      ⚠ zone image '{zoneName}' non trouvée");
        }

        private void UpdateZoneStateVisual(string zoneName, bool isOn)
        {
            foreach (UIElement child in canvasOpus.Children)
            {
                if (child is Border brd && brd.Tag is Dictionary<string, string> zone
                    && zone.GetValueOrDefault("_name", "") == zoneName)
                {
                    brd.BorderBrush = isOn ? Brushes.Lime : Brushes.Orange;
                    string imgKey = isOn ? "image:on" : "image:off";
                    string imgName = zone.GetValueOrDefault(imgKey, "");
                    if (imgName != "on" && imgName != "off" && !string.IsNullOrEmpty(imgName))
                    {
                        var img = LoadImage(imgName);
                        if (img != null) { img.Stretch = Stretch.Uniform; brd.Child = img; }
                    }
                    return;
                }
            }
        }

        private void UpdateZoneStyle(string zoneName, string styleProps)
        {
            foreach (UIElement child in canvasOpus.Children)
            {
                TextBlock tb = null;
                if (child is Grid g && g.Tag is Dictionary<string, string> gz
                    && gz.GetValueOrDefault("_name", "") == zoneName)
                    tb = g.Children.OfType<TextBlock>().FirstOrDefault();

                if (tb == null) continue;
                foreach (var part in styleProps.Split('|'))
                {
                    var kv = part.Split(new[] { ':' }, 2);
                    if (kv.Length < 2) continue;
                    if (kv[0].Trim() == "color")
                        try { tb.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(kv[1].Trim())); } catch { }
                }
                return;
            }
        }

        private void StartAnimation(string zoneName, string animPath)
        {
            string animDir = IOPath.Combine(resourcesPath, "img", "animations", animPath);
            if (!Directory.Exists(animDir))
                animDir = IOPath.Combine(resourcesPath, "animations", animPath);

            if (!Directory.Exists(animDir)) return;

            string firstFrame = Directory.GetFiles(animDir, "*.png").OrderBy(f => f).FirstOrDefault();
            if (firstFrame == null) return;

            foreach (UIElement child in canvasOpus.Children)
            {
                if (child is FrameworkElement fe && fe.Tag is Dictionary<string, string> zone
                    && zone.GetValueOrDefault("_name", "") == zoneName)
                {
                    var img = CreateImageFromFile(firstFrame);
                    if (img == null) return;
                    img.Stretch = Stretch.Uniform;
                    if (fe is Border brd) brd.Child = img;
                    else if (fe is Grid gr)
                    {
                        var old = gr.Children.OfType<Image>().FirstOrDefault();
                        if (old != null) gr.Children.Remove(old);
                        gr.Children.Insert(0, img);
                    }
                    return;
                }
            }
        }

        // ══════════════════════════════════════════════════════════════════
        //  IMAGES
        // ══════════════════════════════════════════════════════════════════

        private Image LoadImage(string imageName)
        {
            if (string.IsNullOrEmpty(imageName)) return null;
            imageName = imageName.Trim();
            string imgBase = IOPath.Combine(resourcesPath, "img");

            // Essai direct
            string direct = IOPath.Combine(imgBase, imageName);
            if (File.Exists(direct)) return CreateImageFromFile(direct);

            string direct2 = IOPath.Combine(resourcesPath, imageName);
            if (File.Exists(direct2)) return CreateImageFromFile(direct2);

            // Recherche récursive (gère les espaces dans les noms de dossiers)
            if (Directory.Exists(imgBase))
            {
                string fileName = IOPath.GetFileName(imageName);
                var found = Directory.GetFiles(imgBase, fileName, SearchOption.AllDirectories)
                    .FirstOrDefault();
                if (found != null) return CreateImageFromFile(found);

                // Sans extension
                string noExt = IOPath.GetFileNameWithoutExtension(imageName);
                found = Directory.GetFiles(imgBase, noExt + ".*", SearchOption.AllDirectories)
                    .FirstOrDefault(f => f.EndsWith(".png") || f.EndsWith(".jpg"));
                if (found != null) return CreateImageFromFile(found);
            }

            LogMessage($"    ✗ Image non trouvée: {imageName}");
            return null;
        }

        private Image CreateImageFromFile(string filePath)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(filePath, UriKind.Absolute);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                return new Image { Source = bmp };
            }
            catch (Exception ex)
            { LogMessage($"    ✗ Erreur image: {ex.Message}"); return null; }
        }

        // ══════════════════════════════════════════════════════════════════
        //  LEDS E/S
        // ══════════════════════════════════════════════════════════════════

        private void UpdateIOLeds()
        {
            SetLed(ledAux1, auxOutputs[0]); SetLed(ledAux2, auxOutputs[1]);
            SetLed(ledAux3, auxOutputs[2]); SetLed(ledAux4, auxOutputs[3]);
            SetLed(ledAux5, auxOutputs[4]); SetLed(ledAux6, auxOutputs[5]);
            SetLed(ledTor1, torOutputs[0]); SetLed(ledTor2, torOutputs[1]);
            SetLed(ledIn1, inputs[0]); SetLed(ledIn2, inputs[1]);
            SetLed(ledAnemo, inputs[2]);
        }

        private void SetLed(Ellipse led, bool on)
        {
            if (led == null) return;
            if (on)
            {
                led.Fill = new SolidColorBrush(Colors.Lime);
                led.Effect = new System.Windows.Media.Effects.DropShadowEffect
                { Color = Colors.Lime, BlurRadius = 8, ShadowDepth = 0 };
            }
            else
            {
                led.Fill = new SolidColorBrush(Color.FromRgb(60, 60, 60));
                led.Effect = null;
            }
        }

        // ══════════════════════════════════════════════════════════════════
        //  HANDLERS UI
        // ══════════════════════════════════════════════════════════════════

        private void ScreenSelector_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (cboScreens.SelectedItem is string s && s != currentScreenId)
            { LoadScreen(s); UpdateSystemState(); }
        }

        private void ReloadScreen_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(currentScreenId)) LoadScreen(currentScreenId);
        }

        private void ClearLog_Click(object sender, RoutedEventArgs e) => txtLog.Text = "";

        private void CopyLog_Click(object sender, RoutedEventArgs e)
        { try { Clipboard.SetText(txtLog.Text); } catch { } }

        // ══════════════════════════════════════════════════════════════════
        //  LOG & ÉTAT
        // ══════════════════════════════════════════════════════════════════

        private void LogMessage(string msg)
        {
            txtLog.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] {msg}\n");
            Dispatcher.BeginInvoke(() => logScrollViewer.ScrollToEnd(),
                DispatcherPriority.Background);
        }

        private void UpdateSystemState()
        {
            txtSystemState.Text =
                $"Écrans : {screens.Count}\n" +
                $"Actif  : {currentScreenId}\n" +
                $"Mémoire: {memory.Count} var.\n" +
                $"Toggles: {toggleStates.Count(kv => kv.Value)} actifs";
        }

        // ══════════════════════════════════════════════════════════════════
        //  UTILITAIRES
        // ══════════════════════════════════════════════════════════════════

        private static (double x, double y) ParseCoord(string s)
        {
            if (string.IsNullOrEmpty(s)) return (0, 0);
            var p = s.Split(',');
            double x = 0, y = 0;
            if (p.Length >= 1) double.TryParse(p[0].Trim(), out x);
            if (p.Length >= 2) double.TryParse(p[1].Trim(), out y);
            return (x, y);
        }
    }

    // ════════════════════════════════════════════════════════════════════
    //  MODÈLES
    // ════════════════════════════════════════════════════════════════════

    public class ScreenConfig
    {
        public string Id { get; set; }
        public string InitActions { get; set; } = "";
        public Dictionary<string, Dictionary<string, string>> Zones { get; set; } = new();
    }

    internal static class StringExt
    {
        public static string OrIfEmpty(this string s, string fallback)
            => string.IsNullOrEmpty(s) ? fallback : s;
    }
}