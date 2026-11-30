using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using SwarmDesk.Models;
using SwarmDesk.Services;
using SwarmDesk.UI;
using Xunit;

namespace SwarmDesk.E2ETests.Infrastructure;

[CollectionDefinition("WpfSta", DisableParallelization = true)]
public sealed class WpfStaCollection : ICollectionFixture<WpfAppFixture>
{
}

public sealed class WpfAppFixture : IAsyncLifetime
{
    private readonly ManualResetEventSlim _ready = new(false);
    private LocalAppDataBackupGuard? _backupGuard;
    private Thread? _staThread;
    private Dispatcher? _dispatcher;
    private Exception? _startupError;
    private string? _prevNoMsgBox;

    public Dispatcher Dispatcher => _dispatcher ?? throw new InvalidOperationException("WPF STA Dispatcher is not initialized.");

    public Task InitializeAsync()
    {
        _prevNoMsgBox = Environment.GetEnvironmentVariable("SWARMDESK_NO_MSGBOX");
        Environment.SetEnvironmentVariable("SWARMDESK_NO_MSGBOX", "1");
        _backupGuard = new LocalAppDataBackupGuard();

        _staThread = new Thread(() =>
        {
            try
            {
                var currentDispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(currentDispatcher));

                if (Application.Current is null)
                {
                    var app = new SwarmDesk.App
                    {
                        ShutdownMode = ShutdownMode.OnExplicitShutdown
                    };
                    app.DispatcherUnhandledException += (_, args) =>
                    {
                        args.Handled = true;
                    };
                    app.InitializeComponent();
                }

                _dispatcher = currentDispatcher;
            }
            catch (Exception ex)
            {
                _startupError = ex;
            }
            finally
            {
                _ready.Set();
            }

            if (_startupError is null)
                Dispatcher.Run();
        });

        _staThread.SetApartmentState(ApartmentState.STA);
        _staThread.IsBackground = true;
        _staThread.Name = "SwarmDesk-E2E-STA";
        _staThread.Start();

        _ready.Wait();

        if (_startupError is not null)
            throw new InvalidOperationException("Failed to initialize WPF STA test host.", _startupError);

        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        try
        {
            if (_dispatcher is not null && !_dispatcher.HasShutdownStarted)
            {
                _dispatcher.Invoke(() =>
                {
                    var windows = Application.Current?.Windows.Cast<Window>().ToList() ?? new();
                    foreach (Window w in windows)
                    {
                        try { w.Close(); } catch { }
                    }
                });
                _dispatcher.InvokeShutdown();
            }
            _staThread?.Join(TimeSpan.FromSeconds(5));
        }
        finally
        {
            Environment.SetEnvironmentVariable("SWARMDESK_NO_MSGBOX", _prevNoMsgBox);
            _backupGuard?.Dispose();
        }

        return Task.CompletedTask;
    }

    public void RunOnSta(Action action)
    {
        if (Dispatcher.CheckAccess())
        {
            action();
            return;
        }

        Dispatcher.Invoke(action);
    }

    public T RunOnSta<T>(Func<T> func)
    {
        if (Dispatcher.CheckAccess())
            return func();

        return Dispatcher.Invoke(func);
    }

    public Task RunOnStaAsync(Func<Task> func)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                await func();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        }));
        return tcs.Task;
    }

    public Task<T> RunOnStaAsync<T>(Func<Task<T>> func)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                var result = await func();
                tcs.SetResult(result);
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        }));
        return tcs.Task;
    }

    /// <summary>
    /// Creates, shows, and renders a MainWindow on the STA thread with clean OfflineSmart defaults
    /// unless custom settings are supplied. Caller must close the returned window on STA thread.
    /// </summary>
    public MainWindow OpenMainWindow(
        AppThemePreference theme = AppThemePreference.Dark,
        double width = 1140,
        double height = 750,
        LlmSettings? customSettings = null)
    {
        var settings = customSettings ?? new LlmSettings
        {
            Provider = LlmProvider.OfflineSmart,
            Theme = theme
        };

        new SettingsService().Save(settings);
        ThemeContractProbe.ApplyTheme(theme);

        var window = new MainWindow();
        window.Width = width;
        window.Height = height;
        window.ShowActivated = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = 20;
        window.Top = 20;
        window.Show();
        UiTree.PumpRender(window);
        return window;
    }

    public static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            if (File.Exists(Path.Combine(dir, "SwarmDesk.csproj")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        return @"C:\Users\prome\.gemini\antigravity\scratch\SwarmDesk";
    }
}
