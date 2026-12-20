using System.IO;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using GUI.Types.GLViewers;
using GUI.Utils;

namespace GUI
{
    /// <summary>
    /// A borderless-content 3D viewport for the SMD Tools VPK viewer.
    /// It hosts the regular VRF model renderer without the official application chrome.
    /// </summary>
    internal sealed class SmdViewportForm : Form
    {
        internal const string Command = "--smd-viewport";

        private readonly string VpkPath;
        private readonly string EntryPath;
        private readonly Panel HostPanel;
        private readonly Label StatusLabel;
        private readonly System.Windows.Forms.Timer PollTimer;
        private TabPage? ViewerTab;
        private bool Attached;
        internal SmdViewportForm(string vpkPath, string entryPath)
        {
            Environment.SetEnvironmentVariable("SMD_VPK_VIEWPORT", "1");
            VpkPath = Path.GetFullPath(vpkPath);
            EntryPath = entryPath.Replace('\\', '/').TrimStart('/');

            Text = "Source 2 Viewer 3D - " + EntryPath;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1024, 620);
            MinimumSize = new Size(520, 340);
            BackColor = Color.FromArgb(24, 26, 30);
            KeyPreview = true;

            HostPanel = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(24, 26, 30),
            };

            StatusLabel = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 26,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(10, 0, 10, 0),
                BackColor = Color.FromArgb(34, 37, 43),
                ForeColor = Color.Gainsboro,
                Text = "正在加载 Source 2 Viewer 3D 渲染器…",
            };

            Controls.Add(HostPanel);
            Controls.Add(StatusLabel);

            PollTimer = new System.Windows.Forms.Timer { Interval = 120 };
            PollTimer.Tick += OnPoll;
            Shown += OnShown;
            FormClosed += OnClosed;
            KeyDown += OnKeyDown;
        }

        private void OnShown(object? sender, EventArgs e)
        {
            PollTimer.Start();
            try
            {
                if (Program.MainForm.Tabs.TabPages.Count == 0)
                {
                    // CreateFileTab inserts after the selected tab, which needs one placeholder
                    // when the hidden host form has not been shown yet.
                    Program.MainForm.Tabs.TabPages.Add(new TabPage("__smd_viewport__"));
                }

                var link = "vpk:" + VpkPath.Replace('\\', '/') + ":" + EntryPath;
                ViewerTab = Program.MainForm.OpenCommandLineArgFile(link);
            }
            catch (Exception ex)
            {
                ShowError(ex.ToString());
            }
        }

        private void OnPoll(object? sender, EventArgs e)
        {
            if (Attached || ViewerTab == null || ViewerTab.IsDisposed)
            {
                return;
            }

            var viewer = GLBaseControl.FindHostedIn(ViewerTab);
            if (viewer?.GLControl is not { } gl)
            {
                return;
            }

            PollTimer.Stop();
            try
            {
                gl.Parent?.Controls.Remove(gl);
                gl.Dock = DockStyle.Fill;
                gl.Margin = Padding.Empty;
                HostPanel.Controls.Add(gl);
                gl.BringToFront();
                FieldInfo? perfField = null;
                for (var type = viewer.GetType(); type != null && perfField == null; type = type.BaseType)
                {
                    perfField = type.GetField("perfDisplay", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                }
                if (perfField?.FieldType.IsEnum == true)
                {
                    perfField.SetValue(viewer, Enum.ToObject(perfField.FieldType, 0));
                }
                Attached = true;
                StatusLabel.Text = "Source 2 Viewer 3D  ·  左键旋转  ·  右键平移  ·  滚轮缩放  ·  " + EntryPath;
            }
            catch (Exception ex)
            {
                ShowError(ex.ToString());
            }
        }

        private void ShowError(string text)
        {
            PollTimer.Stop();
            try
            {
                File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "smd_viewport_error.log"), DateTime.Now.ToString("O") + " " + text + Environment.NewLine);
            }
            catch
            {
            }
            StatusLabel.Text = "无法创建 3D 视图：" + text;
            StatusLabel.ForeColor = Color.FromArgb(255, 138, 128);
            StatusLabel.Height = 48;
        }

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                Close();
            }
        }

        private void OnClosed(object? sender, FormClosedEventArgs e)
        {
            PollTimer.Stop();
            PollTimer.Dispose();
            ViewerTab?.Dispose();
            ViewerTab = null;
        }
    }
}
