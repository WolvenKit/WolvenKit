using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using DynamicData.Binding;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ReactiveUI;
using Serilog;
using Splat;
using Splat.Microsoft.Extensions.DependencyInjection;
using Syncfusion.SfSkinManager;
using Syncfusion.Themes.MaterialDark.WPF;
using WolvenKit.App;
using WolvenKit.App.Helpers;
using WolvenKit.App.Interaction;
using WolvenKit.App.Services;
using WolvenKit.Common.Services;
using WolvenKit.Core.Compression;
using WolvenKit.Core.Exceptions;
using WolvenKit.Core.Interfaces;
using WolvenKit.Helpers;
using WolvenKit.RED4.CR2W;
using WolvenKit.Views.Dialogs.Windows;

namespace WolvenKit
{
    public partial class AppImpl //: Application
    {
        // Determines if the application is in design mode.
        //public static bool IsInDesignMode => !(Current is App) || (bool)DesignerProperties.IsInDesignModeProperty.GetMetadata(typeof(DependencyObject)).DefaultValue;

        private ISettingsManager _settingsManager;
        private ILoggerService _loggerService;

        // Constructor #1
        static AppImpl()
        {

        }

        // Constructor #2
        public AppImpl()
        {
            Directory.SetCurrentDirectory(AppContext.BaseDirectory);

            Init();

            SetupExceptionHandling();

            // load oodle
            _settingsManager = Locator.Current.GetService<ISettingsManager>();
            if (_settingsManager?.IsHealthy() == true && !Oodle.Load(_settingsManager.GetRED4OodleDll()))
            {
                throw new FileNotFoundException($"{Core.Constants.Oodle} not found.");
            }
        }

        // Application OnStartup Override.
        protected override void OnStartup(StartupEventArgs e)
        {
            _settingsManager ??= Locator.Current.GetService<ISettingsManager>();

            _loggerService = Locator.Current.GetService<ILoggerService>();
            _loggerService.Info("Starting application");
            _loggerService.Info($"Version: {_settingsManager.GetVersionNumber()}");

            // Under Wine / Proton the UI is drawn in software, as Windows draws a layered window. With Direct3D, Wine
            // leaves parts of the window unrefreshed when a 3D preview's own window (swap chain) is inside it (#2996).
            // 3D previews still render with Direct3D 11.
            if (WineHelper.IsWine)
            {
                RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
                _loggerService.Info("Running under Wine / Proton: the UI is drawn in software");
            }

            // Register themes before loading any UI to avoid exceptions.
            try
            {
                _loggerService.Info("Registering themes...");
                var themeSettings = BuildTheme(_settingsManager);
                SfSkinManager.RegisterThemeSettings("MaterialDark", themeSettings);
                SfSkinManager.ApplyStylesOnApplication = true;
                _loggerService.Info("Themes registered successfully.");
            }
            catch (WolvenKitException ex)
            {
                _loggerService.Error($"Exception while registering themes: {ex.Message}");
            }

            Interactions.ShowFirstTimeSetup = () =>
            {
                var dialog = new FirstSetupView();

                var result = dialog.ShowDialog() == true;
                return result;
            };


            _loggerService.Debug("Initializing red database");
            Initializations.InitializeThemeHelper();

            Initializations.InitializeSyntaxHighlighting();

            // main app viewmodel
            _loggerService.Debug("Initializing Shell");
            Initializations.InitializeShell(_settingsManager);

            RedImage.LoggerService = _loggerService;
            DiscordHelper.LoggerService = _loggerService;

            _loggerService.Debug("Initializing Discord RPC API");
            DiscordHelper.SetEnabled(_settingsManager.IsDiscordRPCEnabled);
            DiscordHelper.InitializeDiscordRPC();

            _settingsManager
                .WhenPropertyChanged(settings => settings.UiScale)
                .Skip(1)
                .Subscribe(_ => OnUiScaleChanged());

            StartDeferredServiceLoad();

            base.OnStartup(e);
        }

        private static void StartDeferredServiceLoad()
        {
            var thread = new Thread(() =>
            {
                // ~250 ms; cheap, so get it out of the way first
                var cruidService = Locator.Current.GetService<CRUIDService>();
                cruidService?.Load();

                // ~5 000 ms
                var hashService = Locator.Current.GetService<IHashService>();
                hashService?.Load();
            })
            {
                Name = "WolvenKit.DeferredServiceLoad",
                Priority = ThreadPriority.BelowNormal,
                IsBackground = true
            };

            thread.Start();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            Log.Information("Exiting application...");
            Log.CloseAndFlush();

            base.OnExit(e);
        }

        private IServiceProvider Container { get; set; }

        private IHost _host;

        private void Init()
        {
            // Set application licenses.
            Initializations.InitializeLicenses();
            //protobuf
            //RuntimeTypeModel.Default[typeof(IGameArchive)].AddSubType(20, typeof(Archive));

            _host = GenericHost.CreateHostBuilder().Build();

            // Since MS DI container is a different type,
            // we need to re-register the built container with Splat again
            Container = _host.Services;
            Container.UseMicrosoftDependencyResolver();

            MoveOldLogs();

            var path = Path.Combine(ISettingsManager.GetLogsDir(), "applog.txt");
            var outputTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}";

            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Debug()
#if DEBUG

                .WriteTo.Async(a => a.Console(), bufferSize: 1000)
#endif
                .WriteTo.MySink(_host.Services.GetService<MySink>())
                .WriteTo.Async(
                    a => a.File(
                        path,
                        outputTemplate: outputTemplate,
                        rollingInterval: RollingInterval.Day,
                        fileSizeLimitBytes: 100 * 1000 * 1024, // MaxFileSize: 100 MB
                        retainedFileCountLimit: 10,
                        buffered: true, // Allow internal buffering.
                        flushToDiskInterval: TimeSpan.FromMinutes(1)), // Write once per minute.
                    bufferSize: 1000)
                .CreateLogger();
        }

        private void MoveOldLogs()
        {
            var logFolder = ISettingsManager.GetLogsDir();

            var existingLogs = Directory.GetFiles(logFolder, "*.txt");

            foreach (var file in Directory.GetFiles(ISettingsManager.GetAppData(), "applog*.txt", SearchOption.TopDirectoryOnly))
            {
                var fileName = Path.GetFileName(file);
                var destFileName = Path.Combine(logFolder, fileName);

                var rotatingIndex = 1;

                while (existingLogs.Contains(destFileName))
                {
                    destFileName = Path.Combine(logFolder, $"{fileName.Replace(".txt", "")}_{rotatingIndex:D3}.txt");
                    rotatingIndex++;
                }

                FileHelper.SafeMove(file, destFileName);
            }
        }

        private static IThemeSetting BuildTheme(ISettingsManager settingsManager)
        {
            return new MaterialDarkThemeSettings
            {
                PrimaryBackground = new SolidColorBrush(settingsManager.GetThemeAccent()),
                BodyFontSize = 11 * settingsManager.UiScalePercentage,
                HeaderFontSize = 14 * settingsManager.UiScalePercentage,
                SubHeaderFontSize = 13 * settingsManager.UiScalePercentage,
                TitleFontSize = 13 * settingsManager.UiScalePercentage,
                SubTitleFontSize = 12 * settingsManager.UiScalePercentage,
                BodyAltFontSize = 11 * settingsManager.UiScalePercentage,
                FontFamily = new FontFamily("Segoe UI")
            };
        }

        // NOTE: used for debug environment
        public static void UpdateTheme(ISettingsManager settingsManager)
        {
            var window = Application.Current.MainWindow;
            // NOTE: trick SfSkinManager to unregister current ThemeSettings.
            var theme = SfSkinManager.GetTheme(window);

            theme.ThemeName = "";
            var themeSettings = BuildTheme(settingsManager);

            SfSkinManager.RegisterThemeSettings("MaterialDark", themeSettings);
            SfSkinManager.ApplyStylesOnApplication = true;
            SfSkinManager.SetTheme(window, new Theme("MaterialDark"));
            window.InvalidateVisual();
            window.UpdateLayout();
            window.Visibility = Visibility.Collapsed;

            Task.Delay(1000).ContinueWith(_ =>
            {
                Application.Current.Dispatcher.Invoke(() =>
                {
                    window.InvalidateVisual();
                    window.UpdateLayout();
                    window.Visibility = Visibility.Visible;
                });
            });
        }

        private void OnUiScaleChanged()
        {
            DispatcherHelper.RunOnMainThread(async () =>
            {
#if DEBUG
                // NOTE: Allow dynamic scaling to speed-up workflow when working on UI.
                //       You might need to restart manually in some cases.
                UpdateTheme(_settingsManager);
                await Task.CompletedTask;
#else
                await Interactions.ShowMessageBoxAsync("WolvenKit will restart to apply UI changes.", "Restart to scale UI", WMessageBoxButtons.Ok);
                ProcessHelper.Restart(Current);
#endif
            });
        }

        //https://stackoverflow.com/a/46804709/16407587
        private void SetupExceptionHandling()
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                LogUnhandledException((Exception)e.ExceptionObject, "AppDomain.CurrentDomain.UnhandledException");
                if (e.IsTerminating) // And we have no choice but to exit, flush/write any pending logs.
                {
                    Log.CloseAndFlush();
                }
            };

            DispatcherUnhandledException += (s, e) =>
            {
                LogUnhandledException(e.Exception, "Application.Current.DispatcherUnhandledException");
                e.Handled = true;
            };

            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                LogUnhandledException(e.Exception, "TaskScheduler.UnobservedTaskException");
                e.SetObserved();
            };

            RxApp.DefaultExceptionHandler = new DefaultObserverExceptionHandler();
        }

        /// <summary>
        /// This isn't great but can used until each TaskCommand ThrownExceptions can be properly subscribed to.
        /// </summary>
        // https://www.reactiveui.net/docs/handbook/default-exception-handler/
        public class DefaultObserverExceptionHandler : IObserver<Exception>
        {
            public void OnNext(Exception ex)
            {
                if (Debugger.IsAttached) // If we're debugging, break.
                {
                    Debugger.Break();
                }

                LogUnhandledException(ex, "RxApp.DefaultExceptionHandler");
            }

            public void OnError(Exception ex)
            {
                if (Debugger.IsAttached) // If we're debugging, break.
                {
                    Debugger.Break();
                }

                LogUnhandledException(ex, "RxApp.DefaultExceptionHandler");
            }

            public void OnCompleted()
            {
                if (Debugger.IsAttached) // If we're debugging, break.
                {
                    Debugger.Break();
                }
            }
        }

        private static void LogUnhandledException(Exception exception, string source)
        {
            var _logger = Splat.Locator.Current.GetService<ILoggerService>();
            if (_logger == null)
            {
                return;
            }

            var message = $"Unhandled exception ({source})";
            try
            {
                var assemblyName = System.Reflection.Assembly.GetExecutingAssembly().GetName();
                message = string.Format("Unhandled exception in {0} v{1}", assemblyName.Name, assemblyName.Version);
                _logger.Error(message);
            }
            catch (Exception ex)
            {
                _logger.Error(ex);
            }
            finally
            {
                var isInner = false;
                while (exception != null)
                {
                    if (isInner)
                    {
                        _logger.Error("--------- InnerException ---------");
                    }
                    _logger.Error(exception);

                    exception = exception.InnerException;
                    isInner = true;
                }
                //Application.Current.Shutdown();
            }
        }
    }
}
