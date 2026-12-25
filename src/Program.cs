using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace SteamIdle
{
    // One exe, three roles:
    //   SteamIdle.exe                 the window
    //   SteamIdle.exe --idle <appid>  one tiny background process per idled game
    //   SteamIdle.exe --owned         prints the ids of games this account owns
    static class Program
    {
        [DllImport("user32")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--idle") return Worker.Idle(uint.Parse(args[1]));
            if (args.Length == 1 && args[0] == "--owned") return Worker.ListOwned();

            bool first;
            using (Mutex mutex = new Mutex(true, "SteamIdle-single-instance", out first))
            {
                if (!first)
                {
                    MessageBox.Show("掛時數程式已經開著了，請看右下角的系統匣。", "Steam 掛時數");
                    return 0;
                }
                SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            }
            return 0;
        }
    }

    /// <summary>Code that runs inside the background processes.</summary>
    static class Worker
    {
        static void Say(string line)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
            using (Stream o = Console.OpenStandardOutput()) { o.Write(bytes, 0, bytes.Length); o.Flush(); }
        }

        public static int ListOwned()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                using (SteamConnection steam = new SteamConnection())
                    foreach (GameInfo g in Library.ReadAppInfo())
                        if (steam.Owns(g.AppId)) sb.Append(g.AppId).Append('\n');
                Say(sb + "OK");
                return 0;
            }
            catch (Exception e) { Say("ERR " + e.Message); return 1; }
        }

        /// <summary>
        /// Stays connected as the given game until the parent closes our stdin
        /// (which also happens automatically if the parent crashes) or Steam exits.
        /// </summary>
        public static int Idle(uint appId)
        {
            try
            {
                Process steamProcess = Process.GetProcessById(SteamEnv.SteamPid);
                using (SteamConnection steam = new SteamConnection())
                {
                    if (steam.AppId != appId) { Say("ERR Steam 沒有接受這個遊戲"); return 1; }
                    if (!steam.Owns(appId)) { Say("ERR 這個帳號沒有這款遊戲"); return 1; }
                    Say("OK");

                    ManualResetEvent stop = new ManualResetEvent(false);
                    Thread watcher = new Thread(delegate()
                    {
                        try { using (Stream i = Console.OpenStandardInput()) while (i.ReadByte() >= 0) { } }
                        catch (IOException) { }
                        stop.Set();
                    });
                    watcher.IsBackground = true;
                    watcher.Start();

                    while (!stop.WaitOne(1000))
                    {
                        if (steamProcess.HasExited) { Say("ERR Steam 已關閉"); Environment.Exit(1); }
                        steam.DrainCallbacks();
                    }
                }
                return 0;
            }
            catch (ArgumentException) { Say("ERR 請先開啟 Steam"); return 1; }
            catch (Exception e) { Say("ERR " + e.Message); return 1; }
        }
    }

    /// <summary>Parent-side handle to one background process.</summary>
    sealed class IdleSession
    {
        readonly Process process;
        readonly Stopwatch clock = new Stopwatch(), sinceExit = new Stopwatch();
        volatile string error;
        volatile bool stopping, exited;

        public IdleSession(uint appId)
        {
            ProcessStartInfo info = WorkerStartInfo("--idle " + appId);
            info.EnvironmentVariables["SteamAppId"] = appId.ToString();
            info.EnvironmentVariables["SteamGameId"] = appId.ToString();
            info.RedirectStandardInput = true;
            process = new Process();
            process.StartInfo = info;
            process.EnableRaisingEvents = true;
            process.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
            {
                if (e.Data == null) return;
                if (e.Data == "OK") lock (clock) clock.Start();
                else if (e.Data.StartsWith("ERR ")) error = e.Data.Substring(4);
            };
            process.Exited += delegate { lock (clock) clock.Stop(); sinceExit.Start(); exited = true; };
            process.Start();
            process.BeginOutputReadLine();
        }

        public static ProcessStartInfo WorkerStartInfo(string args)
        {
            ProcessStartInfo info = new ProcessStartInfo(Application.ExecutablePath, args);
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardOutput = true;
            info.StandardOutputEncoding = Encoding.UTF8;
            return info;
        }

        public bool Exited { get { return exited; } }
        /// <summary>Steam keeps reporting a game as running for a few seconds after we stop.</summary>
        public bool JustExited { get { return exited && sinceExit.Elapsed < TimeSpan.FromSeconds(20); } }
        public bool Active { get { return !exited && !stopping; } }
        public TimeSpan Elapsed { get { lock (clock) return clock.Elapsed; } }

        public string Status
        {
            get
            {
                if (error != null) return error;
                if (exited) return stopping ? "已停止" : "意外中斷";
                if (stopping) return "停止中…";
                return Elapsed > TimeSpan.Zero ? "掛機中" : "連線中…";
            }
        }

        public void Stop()
        {
            if (stopping || exited) return;
            stopping = true;
            try { process.StandardInput.Close(); } catch (IOException) { }
        }
    }
}
