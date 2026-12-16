using System.Threading;
using System.Windows;

namespace PandoraMini;

public partial class App : Application
{
    Mutex? instanceMutex;
    EventWaitHandle? showSignal;
    MainWindow? window;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Length > 0 && e.Args[0] == "--selftest")
        {
            // Checks the API handshake with a fake account: a "wrong password" answer means encryption and clock sync work.
            System.Threading.Tasks.Task.Run(async () =>
            {
                string result;
                try { await new Pandora.PandoraClient().LoginAsync("selftest@example.invalid", "not-a-password"); result = "unexpected: login succeeded"; }
                catch (System.Exception ex) { result = ex is Pandora.PandoraException p ? $"code {p.Code}: {p.Message}" : ex.ToString(); }
                Log.Write("Selftest: " + result);
                Dispatcher.Invoke(Shutdown);
            });
            return;
        }

        // One copy at a time: starting it again just brings the player back. (--preview is a developer aid and skips this.)
        var first = true;
        if (System.Array.IndexOf(e.Args, "--preview") < 0)
            instanceMutex = new Mutex(true, @"Local\PandoraMini.Instance", out first);
        if (!first)
        {
            try { EventWaitHandle.OpenExisting(@"Local\PandoraMini.Show").Set(); } catch { }
            Shutdown();
            return;
        }
        showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PandoraMini.Show");
        new Thread(() =>
        {
            while (showSignal.WaitOne()) Dispatcher.Invoke(() => window?.ShowPlayerWindow());
        }) { IsBackground = true }.Start();

        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Write("Unhandled: " + ex.Exception);
            ex.Handled = true;
        };

        System.Windows.Forms.Application.SetColorMode(System.Windows.Forms.SystemColorMode.Dark);

        window = new MainWindow();
        window.Show();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        window?.Quit();
        base.OnSessionEnding(e);
    }
}
