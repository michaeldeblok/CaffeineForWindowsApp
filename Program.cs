using System;
using System.Threading;
using System.Windows.Forms;

namespace CaffeineForWindowsApp
{
    internal static class Program
    {
        internal const string MutexName = "CaffeineForWindowsApp.SingleInstance";

        [STAThread]
        private static int Main(string[] args)
        {
            Options options;
            try
            {
                options = Options.Parse(args);
            }
            catch (ArgumentException ex)
            {
                NativeMethods.TryAttachConsole();
                Console.Error.WriteLine(ex.Message);
                Console.Error.WriteLine();
                Console.Error.WriteLine(Options.Usage);
                return 2;
            }

            if (options.Help)
            {
                NativeMethods.TryAttachConsole();
                Console.WriteLine(Options.Usage);
                return 0;
            }

            AppConfig config;
            try
            {
                config = AppConfig.Load(options.ConfigPath);
            }
            catch (Exception ex)
            {
                NativeMethods.TryAttachConsole();
                Console.Error.WriteLine("Could not read config: " + ex.Message);
                return 2;
            }

            Logger.Init(config.DebugLog);
            string mode = Modes.Resolve(options.ModeOverride ?? config.Mode);

            if (options.SelfTest)
            {
                return Diagnostics.RunSelfTest(config, mode, options.ReportPath);
            }

            if (options.Status)
            {
                return Diagnostics.RunStatus(config, mode);
            }

            if (options.Once)
            {
                NativeMethods.TryAttachConsole();
                PokeResult result = Runner.Poke(config, mode);
                Logger.Info("once: " + result);
                Console.WriteLine(result.ToString());
                return result.Outcome == PokeOutcome.Failed ? 1 : 0;
            }

            return RunResident(config, mode);
        }

        private static int RunResident(AppConfig config, string mode)
        {
            bool created;
            using (var mutex = new Mutex(true, MutexName, out created))
            {
                if (!created)
                {
                    Logger.Info("already running, second instance exiting");
                    return 3;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
                {
                    Logger.Error("UI thread exception: " + e.Exception);
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
                {
                    Logger.Error("Fatal: " + e.ExceptionObject);
                };

                Application.Run(new TrayContext(config, mode));
                GC.KeepAlive(mutex);
            }

            return 0;
        }
    }
}
