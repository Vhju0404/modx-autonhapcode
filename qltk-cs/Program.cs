using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using ModX.AutoNhapCode.Core;
using ModX.AutoNhapCode.Models;
using ModX.AutoNhapCode.UI;

namespace ModX.AutoNhapCode
{
    internal static class Program
    {
        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        [STAThread]
        private static int Main(string[] args)
        {
            string baseDir = ResolveBaseDir();

            bool isSelfTest = false;
            bool autoBatchHeadless = false;
            int overrideMaxTabs = 0;

            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--selftest", StringComparison.OrdinalIgnoreCase)) isSelfTest = true;
                else if (string.Equals(args[i], "--auto-batch-headless", StringComparison.OrdinalIgnoreCase))
                {
                    autoBatchHeadless = true;
                    if (i + 1 < args.Length && int.TryParse(args[i + 1], out int mt) && mt >= 1 && mt <= 200)
                    {
                        overrideMaxTabs = mt;
                        i++;
                    }
                }
            }

            if (isSelfTest)
            {
                try { AttachConsole(-1); } catch { }
                return SelfTest.Run(baseDir);
            }

            using var mutex = new Mutex(true, @"Local\ModX_HTeam_AutoNhapCode_QLTK_v110", out bool createdNew);
            if (!createdNew)
            {
                MessageBox.Show("MOD X · Auto Nhập Code đang mở sẵn trên máy này.", "MOD X · H TEAM", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }

            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string crashLog = Path.Combine(baseDir, "data", "crash.log");
            Application.ThreadException += (_, e) => WriteCrash(crashLog, e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => WriteCrash(crashLog, e.ExceptionObject as Exception);

            var store = new VaultStore(Path.Combine(baseDir, "data"));
            if (overrideMaxTabs > 0)
            {
                var cfg = store.GetSettings();
                cfg.MaxTabs = overrideMaxTabs;
                if (overrideMaxTabs >= 50 && cfg.StaggerMs > 300) cfg.StaggerMs = 250;
                store.SaveSettings(cfg);
            }

            MainForm form = null;
            using var mgr = new BotManager(store, baseDir, () => form?.MarkDirty());
            mgr.Start();

            form = new MainForm(mgr, baseDir, autoBatchHeadless);
            Application.Run(form);
            return 0;
        }

        private static string ResolveBaseDir()
        {
            string exeDir = AppContext.BaseDirectory;
            if (Directory.Exists(Path.Combine(exeDir, "game")) || Directory.Exists(Path.Combine(exeDir, "data")))
                return exeDir;
            string cwd = Directory.GetCurrentDirectory();
            if (Directory.Exists(Path.Combine(cwd, "game")) || Directory.Exists(Path.Combine(cwd, "data")))
                return cwd;
            return exeDir;
        }

        private static void WriteCrash(string path, Exception ex)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
                File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n\r\n", new UTF8Encoding(false));
            }
            catch { }
        }
    }
}
