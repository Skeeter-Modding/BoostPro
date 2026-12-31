using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BoostProUI
{
    public class MainForm : Form
    {
        private static readonly string CurrentVersion = UpdateRelease.FormatApplicationVersion(
            typeof(MainForm).Assembly.GetName().Version
            ?? throw new InvalidOperationException("Application assembly version is missing."));
        private const string GitHubRepo = "Skeeter-Modding/BoostPro";

        private readonly Dictionary<string, CheckBox> _checks = new Dictionary<string, CheckBox>();
        private ComboBox _profileBox = null!;
        private Button _btnOptimize = null!, _btnRestore = null!, _btnPreview = null!, _btnMeasure = null!;
        private RichTextBox _output = null!;
        private ProgressBar _progress = null!;
        private Label _status = null!, _stats = null!;
        private System.Windows.Forms.Timer _timer = null!;
        private readonly Optimizer _optimizer;
        private bool _applyingProfile;
        private string _logPath = "";

        public MainForm()
        {
            _optimizer = new Optimizer(msg => Log(msg));
            InitializeUI();
            ApplyProfile(ProfileKind.Safe);
            Log($"BoostPro {CurrentVersion} — honest optimizer. Safe profile is the default.");
            Log("Every change records prior state to a snapshot first; Restore puts back exactly that state.");
            Log("Use Preview (dry run) to see exactly what will change. Nothing here guarantees FPS.");
            _ = CheckForUpdatesAsync();
        }

        private void InitializeUI()
        {
            Text = "BoostPro - Honest Windows Optimizer";
            Size = new Size(980, 860);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(24, 24, 24);

            var title = new Label
            {
                Text = "⚡ BoostPro",
                Font = new Font("Segoe UI", 24, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 230, 255),
                Location = new Point(25, 15),
                AutoSize = true
            };
            Controls.Add(title);

            var subtitle = new Label
            {
                Text = "by Skeeter | Snapshot-first optimization: measure, preview, apply, restore exactly",
                Font = new Font("Segoe UI", 10),
                ForeColor = Color.FromArgb(160, 160, 160),
                Location = new Point(25, 55),
                AutoSize = true
            };
            Controls.Add(subtitle);

            _status = new Label
            {
                Text = IsAdministrator() ? "● Ready (Administrator)" : "⚠️ Not running as Administrator",
                Font = new Font("Segoe UI", 10, FontStyle.Bold),
                ForeColor = IsAdministrator() ? Color.LightGreen : Color.Orange,
                Location = new Point(25, 80),
                AutoSize = true
            };
            Controls.Add(_status);

            _stats = new Label
            {
                Text = "RAM/CPU: measuring…",
                Font = new Font("Segoe UI", 9),
                ForeColor = Color.White,
                Location = new Point(560, 25),
                Size = new Size(390, 45)
            };
            Controls.Add(_stats);

            var profileLabel = new Label
            {
                Text = "Profile:",
                Font = new Font("Segoe UI", 10, FontStyle.Bold),
                ForeColor = Color.White,
                Location = new Point(25, 112),
                AutoSize = true
            };
            Controls.Add(profileLabel);

            _profileBox = new ComboBox
            {
                Location = new Point(95, 108),
                Size = new Size(220, 28),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = new Font("Segoe UI", 10)
            };
            _profileBox.Items.AddRange(new object[]
            {
                "Safe (recommended)", "Gaming", "Aggressive (read the warnings)", "Custom"
            });
            _profileBox.SelectedIndex = 0;
            _profileBox.SelectedIndexChanged += (s, e) =>
            {
                if (_applyingProfile) return;
                var kind = SelectedProfile();
                if (kind != ProfileKind.Custom) ApplyProfile(kind);
            };
            Controls.Add(_profileBox);

            var profileHelp = new Label
            {
                Text = "Safe = reversible, low side effects. Gaming = capture/power tweaks. Aggressive = closes apps, network + memory changes with real trade-offs.",
                Font = new Font("Segoe UI", 8, FontStyle.Italic),
                ForeColor = Color.FromArgb(150, 150, 150),
                Location = new Point(330, 112),
                Size = new Size(620, 32)
            };
            Controls.Add(profileHelp);

            // Tweak checkboxes generated from the catalog so UI, profiles and README cannot drift apart.
            var group = new GroupBox
            {
                Text = "  Tweaks (risk label + expected effect on hover)",
                Font = new Font("Segoe UI", 11, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 230, 255),
                Location = new Point(20, 150),
                Size = new Size(925, 330)
            };
            Controls.Add(group);

            var tips = new ToolTip();
            int col = 0, row = 0;
            foreach (var tweak in CoreLogic.Tweaks)
            {
                var chk = new CheckBox
                {
                    Text = $"[{tweak.Risk}] {tweak.Label}",
                    Location = new Point(15 + col * 460, 28 + row * 29),
                    Size = new Size(445, 26),
                    ForeColor = tweak.Risk == RiskLevel.Aggressive ? Color.FromArgb(255, 190, 120)
                              : tweak.Risk == RiskLevel.Moderate ? Color.FromArgb(255, 235, 170)
                              : Color.FromArgb(220, 220, 220),
                    Font = new Font("Segoe UI", 8.5f)
                };
                tips.SetToolTip(chk, tweak.ExpectedEffect);
                chk.CheckedChanged += (s, e) =>
                {
                    if (_applyingProfile) return;
                    _applyingProfile = true;
                    _profileBox.SelectedIndex = 3; // Custom
                    _applyingProfile = false;
                };
                _checks[tweak.Id] = chk;
                group.Controls.Add(chk);
                row++;
                if (row >= 10) { row = 0; col++; }
            }

            _output = new RichTextBox
            {
                Location = new Point(20, 490),
                Size = new Size(925, 210),
                BackColor = Color.FromArgb(18, 18, 18),
                ForeColor = Color.FromArgb(210, 210, 210),
                Font = new Font("Consolas", 9),
                ReadOnly = true,
                BorderStyle = BorderStyle.None
            };
            Controls.Add(_output);

            _progress = new ProgressBar
            {
                Location = new Point(20, 708),
                Size = new Size(925, 22),
                Style = ProgressBarStyle.Continuous,
                Visible = false
            };
            Controls.Add(_progress);

            _btnPreview = MakeButton("👁 PREVIEW (DRY RUN)", 20, Color.FromArgb(70, 90, 110), BtnPreview_Click);
            _btnMeasure = MakeButton("📏 MEASURE NOW", 255, Color.FromArgb(70, 90, 110), BtnMeasure_Click);
            _btnOptimize = MakeButton("⚡ OPTIMIZE", 490, Color.FromArgb(0, 150, 220), BtnOptimize_Click);
            _btnRestore = MakeButton("🔄 RESTORE FROM SNAPSHOT", 725, Color.FromArgb(90, 90, 100), BtnRestore_Click);
            Controls.AddRange(new Control[] { _btnPreview, _btnMeasure, _btnOptimize, _btnRestore });

            _timer = new System.Windows.Forms.Timer { Interval = 5000 };
            _timer.Tick += (s, e) => UpdateStats();
            _timer.Start();
            UpdateStats();
        }

        private Button MakeButton(string text, int x, Color color, EventHandler handler)
        {
            var btn = new Button
            {
                Text = text,
                Location = new Point(x, 742),
                Size = new Size(220, 52),
                BackColor = color,
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 10, FontStyle.Bold),
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 0;
            btn.Click += handler;
            return btn;
        }

        private ProfileKind SelectedProfile() => _profileBox.SelectedIndex switch
        {
            0 => ProfileKind.Safe,
            1 => ProfileKind.Gaming,
            2 => ProfileKind.Aggressive,
            _ => ProfileKind.Custom
        };

        private void ApplyProfile(ProfileKind kind)
        {
            _applyingProfile = true;
            var selected = CoreLogic.ProfileSelection(kind);
            foreach (var kv in _checks) kv.Value.Checked = selected.Contains(kv.Key);
            _applyingProfile = false;
        }

        // Capture UI state on the UI thread into a plain set (fixes cross-thread control reads).
        private HashSet<string> CaptureSelection() =>
            new HashSet<string>(_checks.Where(kv => kv.Value.Checked).Select(kv => kv.Key));

        private void UpdateStats()
        {
            // Cheap stats only; full Metrics.Capture (1s CPU sample) runs on demand, off the timer.
            try
            {
                _stats.Text = Metrics.QuickStats();
            }
            catch (Exception ex) { _stats.Text = "Stats unavailable: " + ex.Message; }
        }

        private void Log(string message)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(() => Log(message))); } catch { /* form closing */ }
                return;
            }
            _output.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}\n");
            _output.ScrollToCaret();
            try
            {
                if (!string.IsNullOrEmpty(_logPath))
                    File.AppendAllText(_logPath, $"[{DateTime.Now:o}] {message}\n");
            }
            catch { /* log file is best-effort; UI log already shown */ }
        }

        private void SetBusy(bool busy, string status)
        {
            _btnOptimize.Enabled = _btnRestore.Enabled = _btnPreview.Enabled = _btnMeasure.Enabled = !busy;
            _progress.Visible = busy;
            _status.Text = status;
            _status.ForeColor = busy ? Color.Yellow : Color.LightGreen;
        }

        private void BtnMeasure_Click(object? sender, EventArgs e)
        {
            var sample = Metrics.Capture();
            Log("MEASURE: " + sample.Describe());
            Log("Compare this before/after in the same conditions. RAM available and process/service counts are the honest signals; CPU % is a 1-second sample.");
        }

        private void BtnPreview_Click(object? sender, EventArgs e)
        {
            var selected = CaptureSelection();
            var profile = SelectedProfile();
            Log($"--- DRY RUN ({profile}) — nothing will be changed ---");
            foreach (var tweak in CoreLogic.Tweaks.Where(t => selected.Contains(t.Id)))
                Log($"  [{tweak.Risk}] {tweak.Label} — {tweak.ExpectedEffect}");
            if (selected.Contains("services"))
                Log("  Services that would be stopped if running: " + string.Join(", ", CoreLogic.ServicesFor(profile)));
            if (selected.Contains("startup"))
                foreach (string item in _optimizer.PreviewStartupItems()) Log("  Startup: " + item);
            if (selected.Contains("killbloat") || selected.Contains("trim"))
            {
                var apps = _optimizer.FindClosableApps();
                Log(apps.Count == 0
                    ? "  Background apps: none of the listed apps are running."
                    : "  Background apps currently running: " + string.Join(", ",
                        apps.Select(a => $"{a.name} (PID {a.pid}, {CoreLogic.FormatBytes(a.ramBytes)})")));
            }
            if (selected.Contains("temp"))
            {
                long bytes = Metrics.TempBytes(TimeSpan.FromDays(1), countOnly: true, out int count);
                Log($"  Temp: {count} file(s) older than 1 day, {CoreLogic.FormatBytes(bytes)} would be deleted.");
            }
            Log("--- end dry run ---");
        }

        private async void BtnOptimize_Click(object? sender, EventArgs e)
        {
            var selected = CaptureSelection();
            var profile = SelectedProfile();
            if (selected.Count == 0) { MessageBox.Show("Select at least one tweak, or pick a profile."); return; }

            // Confirmation for the one destructive-by-design step, with the exact list.
            List<(string name, int pid, long ramBytes)> appsToClose = new List<(string, int, long)>();
            if (selected.Contains("killbloat") || selected.Contains("trim"))
            {
                appsToClose = _optimizer.FindClosableApps();
                if (selected.Contains("killbloat") && appsToClose.Count > 0)
                {
                    string list = string.Join("\n", appsToClose.Select(a =>
                        $"• {a.name} (PID {a.pid}, {CoreLogic.FormatBytes(a.ramBytes)})"));
                    var answer = MessageBox.Show(
                        "BoostPro will CLOSE these apps. Unsaved work in them will be lost:\n\n" + list + "\n\nContinue?",
                        "Close background apps?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (answer != DialogResult.Yes) { Log("Optimize cancelled at app-close confirmation."); return; }
                }
            }

            SetBusy(true, "● Optimizing…");
            try
            {
                var results = await Task.Run(() => RunOptimizations(selected, profile, appsToClose));
                string summary = CoreLogic.Summarize(results);
                Log("RESULT: " + summary);
                var failed = results.Where(r => !r.Success && !r.Skipped).ToList();
                MessageBox.Show(
                    failed.Count == 0
                        ? $"Done. {summary}.\n\nSnapshot saved. Use RESTORE FROM SNAPSHOT to undo exactly."
                        : $"Finished with failures. {summary}.\n\nFailed:\n" +
                          string.Join("\n", failed.Select(f => $"• {f.Step}: {f.Detail}")) +
                          "\n\nSnapshot saved for everything that did change.",
                    failed.Count == 0 ? "BoostPro" : "BoostPro — some steps failed",
                    MessageBoxButtons.OK,
                    failed.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                Log("[FAIL] optimize run: " + ex.Message);
                MessageBox.Show("Optimize failed: " + ex.Message, "BoostPro", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { SetBusy(false, "● Ready"); UpdateStats(); }
        }

        private List<CoreLogic.StepResult> RunOptimizations(
            HashSet<string> selected, ProfileKind profile,
            List<(string name, int pid, long ramBytes)> appsToClose)
        {
            Directory.CreateDirectory(Snapshot.SnapshotDir);
            _logPath = Path.Combine(Snapshot.SnapshotDir,
                "boostpro-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");

            var before = Metrics.Capture();
            Log("BEFORE: " + before.Describe());

            // Merge into any existing snapshot so Restore still reaches the true original state.
            var snapshot = Snapshot.Load() ?? new Snapshot();
            snapshot.Profile = profile.ToString();
            snapshot.MetricsBefore = before.Describe();

            var results = new List<CoreLogic.StepResult>();
            void Add(CoreLogic.StepResult r) { results.Add(r); snapshot.Save(); }
            void AddMany(IEnumerable<CoreLogic.StepResult> rs) { results.AddRange(rs); snapshot.Save(); }

            if (selected.Contains("killbloat")) Add(_optimizer.CloseApps(appsToClose));
            if (selected.Contains("trim")) Add(_optimizer.TrimApps(appsToClose));
            if (selected.Contains("services")) AddMany(_optimizer.StopServices(CoreLogic.ServicesFor(profile), snapshot));
            if (selected.Contains("temp")) Add(_optimizer.ClearTempFiles());
            if (selected.Contains("startup")) Add(_optimizer.DisableStartupItems(snapshot));
            if (selected.Contains("backgroundapps"))
                Add(_optimizer.RegistryTweak("background apps", _optimizer.ApplyBackgroundApps, snapshot));
            if (selected.Contains("visualfx"))
                Add(_optimizer.RegistryTweak("visual effects", _optimizer.ApplyVisualEffects, snapshot));
            if (selected.Contains("gamedvr"))
                Add(_optimizer.RegistryTweak("Game DVR", _optimizer.ApplyGameDvr, snapshot));
            if (selected.Contains("fullscreen"))
                Add(_optimizer.RegistryTweak("fullscreen optimizations", _optimizer.ApplyFullscreen, snapshot));
            if (selected.Contains("gpusched"))
                Add(_optimizer.RegistryTweak("GPU scheduling (restart to apply)", _optimizer.ApplyGpuScheduling, snapshot));
            if (selected.Contains("telemetry"))
                Add(_optimizer.RegistryTweak("telemetry reduction", _optimizer.ApplyTelemetry, snapshot));
            if (selected.Contains("network"))
                Add(_optimizer.RegistryTweak("network (Nagle per interface)", _optimizer.ApplyNetwork, snapshot));
            if (selected.Contains("gamepriority"))
            {
                Add(_optimizer.RegistryTweak("MMCSS Games profile", _optimizer.ApplyGameProfile, snapshot));
                Add(_optimizer.RaiseForegroundPriority(snapshot));
            }
            if (selected.Contains("power"))
                Add(_optimizer.SetPowerPlan("High Performance power plan", "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", snapshot));
            if (selected.Contains("ultimatepower"))
                Add(_optimizer.SetUltimatePowerPlan(snapshot));
            if (selected.Contains("coreparking"))
                Add(_optimizer.SetCoreParking(snapshot));
            if (selected.Contains("timerres"))
                Add(_optimizer.HoldTimerResolution());
            if (selected.Contains("standby"))
                Add(_optimizer.PurgeStandby());
            if (selected.Contains("memcompression"))
                Add(_optimizer.SetMemoryCompression(enable: false, snapshot));

            var after = Metrics.Capture();
            snapshot.MetricsAfter = after.Describe();
            snapshot.Save();
            Log("AFTER:  " + after.Describe());
            Log($"Snapshot: {Snapshot.SnapshotPath} | Log: {_logPath}");
            return results;
        }

        private async void BtnRestore_Click(object? sender, EventArgs e)
        {
            var snapshot = Snapshot.Load();
            if (snapshot == null)
            {
                MessageBox.Show(
                    "No snapshot found. BoostPro can only restore changes it recorded.\n" +
                    "If you used an older BoostPro version, its changes were not recorded and must be undone manually.",
                    "Nothing to restore", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            SetBusy(true, "● Restoring from snapshot…");
            try
            {
                var results = await Task.Run(() => RunRestore(snapshot));
                string summary = CoreLogic.Summarize(results);
                Log("RESTORE RESULT: " + summary);
                MessageBox.Show($"Restore finished. {summary}.",
                    "BoostPro", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Log("[FAIL] restore run: " + ex.Message);
                MessageBox.Show("Restore failed: " + ex.Message, "BoostPro", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { SetBusy(false, "● Ready"); UpdateStats(); }
        }

        private List<CoreLogic.StepResult> RunRestore(Snapshot snapshot)
        {
            var results = new List<CoreLogic.StepResult>();
            _optimizer.ReleaseTimerResolution();
            results.AddRange(_optimizer.RestoreServices(snapshot));
            results.AddRange(SnapshotRegistry.RestoreAll(snapshot));
            results.AddRange(_optimizer.RestoreMovedFiles(snapshot));
            results.AddRange(_optimizer.RestorePower(snapshot));
            results.Add(_optimizer.RestoreGamePriority(snapshot));
            if (snapshot.MemoryCompressionWasEnabled == true)
                results.Add(_optimizer.SetMemoryCompression(enable: true, snapshot));
            foreach (var r in results)
                Log(r.Skipped ? $"[skip] {r.Step}: {r.Detail}"
                  : r.Success ? $"[ok] {r.Step} {r.Detail}".Trim()
                  : $"[FAIL] {r.Step}: {r.Detail}");
            return results;
        }

        private async Task CheckForUpdatesAsync()
        {
            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                client.DefaultRequestHeaders.Add("User-Agent", "BoostPro-UpdateChecker");
                string json = await client.GetStringAsync($"https://api.github.com/repos/{GitHubRepo}/releases/latest");
                if (!UpdateRelease.TryParseLatest(json, CurrentVersion, out var release) || release == null)
                {
                    Log("Update check complete: no newer release with a verifiable setup installer was found.");
                    return;
                }

                Log($"BoostPro {release.Version} is available. Downloading its setup installer and verifying SHA-256…");
                using var downloadClient = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
                downloadClient.DefaultRequestHeaders.Add("User-Agent", "BoostPro-UpdateChecker");
                string destination = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "BoostPro", "Updates");
                string installer = await release.DownloadInstallerAsync(downloadClient, destination);
                Log($"Update {release.Version} downloaded and verified: {installer}. Close BoostPro and run the installer to update.");
            }
            catch (Exception ex)
            {
                Log("Update check failed (ignored): " + ex.Message);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _optimizer.ReleaseTimerResolution();
            _timer.Stop();
            base.OnFormClosing(e);
        }

        private static bool IsAdministrator()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        [STAThread]
        static void Main()
        {
            using var mutex = new Mutex(true, "BoostPro_SingleInstance", out bool createdNew);
            if (!createdNew)
            {
                MessageBox.Show("BoostPro is already running.", "BoostPro",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
