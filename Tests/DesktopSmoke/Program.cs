using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CoreShift.Desktop;
using Microsoft.Web.WebView2.Wpf;

// Interactive Windows desktop required. The test uses its own settings and
// never launches a profile, deletes cleanup candidates or applies tweaks.
internal static class Program
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Type WindowType = typeof(MainWindow);

    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/CoreShift.Desktop;component/Theme.xaml", UriKind.Relative)
        });
        app.Dispatcher.InvokeAsync(async () =>
        {
            try { await CheckAsync(args.Contains("--web")); app.Shutdown(0); }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        });
        return app.Run();
    }

    private static async Task CheckAsync(bool web)
    {
        var storage = WindowType.Assembly.GetType("CoreShift.Desktop.LocalState", throwOnError: true)!;
        var profile = Directory.CreateTempSubdirectory("CoreShift-Smoke-");
        var state = Activator.CreateInstance(storage, [profile.FullName])!;
        var window = (MainWindow)WindowType.GetConstructors(Private).Single().Invoke([state]);
        object? Field(string name) => WindowType.GetField(name, Private)!.GetValue(window);
        object? Call(string name) => WindowType.GetMethod(name, Private)!.Invoke(window, null);
        T Find<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
        void Click(string name) => Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        if (web) Call("EnableWebInterface");
        window.ShowActivated = window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -2600;
        window.Width = 1230;
        window.Height = 810;
        window.Show();
        try
        {
            await Task.Delay(7500);
            if (web && Field("webReady") is not true)
                throw new InvalidOperationException("WebView2 did not load.");
            Measure(Field("webView") as WebView2);
            await Task.Delay(6000);
            Measure(Field("webView") as WebView2);
            if (!Find<TextBlock>("RamPercent").Text.Contains('%') || !Find<TextBlock>("CpuLoadText").Text.Contains('%'))
                throw new InvalidOperationException("No live CPU/RAM readings.");
            if (web)
            {
                var core = ((WebView2)Field("webView")!).CoreWebView2;
                if (await core.ExecuteScriptAsync("document.querySelectorAll('.nav-button').length === 10 && document.getElementById('advice-title').innerText.length > 0") != "true")
                    throw new InvalidOperationException("The web overview is incomplete.");
            }
            else
            {
                Click("MarkButton");
                if (!Find<TextBlock>("MarkStatus").IsVisible) throw new InvalidOperationException("Missing baseline.");
                string[] pages = ["PcInfo", "Memory", "Clean", "Tweaks", "Packages", "Personalization",
                    "Privacy", "Profile", "Snapshots", "Overview"];
                foreach (string page in pages)
                {
                    Find<RadioButton>(page + "Nav").IsChecked = true;
                    await Task.Delay(750);
                    if (!Find<FrameworkElement>(page + "Page").IsVisible)
                        throw new InvalidOperationException("Navigation failed for " + page);
                }
                if (!Find<TextBlock>("MarkStatus").IsVisible) throw new InvalidOperationException("Baseline lost.");
                Click("MarkButton");
                if (Find<TextBlock>("MarkStatus").IsVisible) throw new InvalidOperationException("Baseline not cleared.");
                var drawer = Find<Expander>("BoardDrawer");
                drawer.IsExpanded = true;
                Click("BoardModeToggle");
                if (Field("boardViewport") is null) throw new InvalidOperationException("3D unavailable.");
                drawer.IsExpanded = false;
                if (Field("boardViewport") is not null) throw new InvalidOperationException("3D still active.");
            }
            window.Hide();
            await Task.Delay(250);
            if (Field("overviewTimer") is DispatcherTimer { IsEnabled: true } ||
                Field("memoryTimer") is DispatcherTimer { IsEnabled: true })
                throw new InvalidOperationException("Unexpected background polling.");
            Console.WriteLine("PASS " + (web ? "WebView2" : "WPF"));
        }
        finally
        {
            await (Task)Call("ExitAsync")!;
            if (profile.Exists && !profile.EnumerateFileSystemInfos().Any()) profile.Delete();
        }
    }

    private static void Measure(WebView2? web)
    {
        var ids = new HashSet<int> { Environment.ProcessId };
        if (web is not null)
            ids.UnionWith(web.CoreWebView2.Environment.GetProcessInfos().Select(info => info.ProcessId));
        long committed = 0, resident = 0;
        foreach (int id in ids)
        {
            using var process = Process.GetProcessById(id);
            committed += process.PrivateMemorySize64;
            resident += process.WorkingSet64;
        }
        Console.WriteLine($"Процессов {ids.Count} · частная память {committed / 1048576d:F1} МБ · сумма рабочих наборов {resident / 1048576d:F1} МБ");
    }
}
