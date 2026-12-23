namespace CodexUsageWidget;

internal static class Program
{
    internal const string ShowEventName = "CodexUsageWidget.ShowWidget";

    [STAThread]
    private static void Main()
    {
        using var singleInstance = new Mutex(
            initiallyOwned: true,
            name: "CodexUsageWidget.SingleInstance",
            createdNew: out bool createdNew);

        if (!createdNew)
        {
            TrySignalExistingInstance();
            return;
        }

        ApplicationConfiguration.Initialize();

        Application.ThreadException += (_, e) =>
        {
            AppLog.Write("UI exception", e.Exception);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                AppLog.Write("Unhandled exception", ex);
        };

        try
        {
            Application.Run(new WidgetApplicationContext());
        }
        catch (Exception ex)
        {
            AppLog.Write("Fatal startup error", ex);
            MessageBox.Show(
                $"{ex.Message}\n\nLog:\n{AppLog.LogPath}",
                "Codex Usage Widget",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private static void TrySignalExistingInstance()
    {
        try
        {
            using EventWaitHandle showEvent = EventWaitHandle.OpenExisting(ShowEventName);
            showEvent.Set();
        }
        catch
        {
            // Ignore if the existing instance has not created the signal yet.
        }
    }
}
