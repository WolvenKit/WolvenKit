#nullable enable

using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using HelixToolkit.Wpf.SharpDX;
using Splat;
using WolvenKit.App.Services;
using WolvenKit.App.ViewModels.Shell;
using WolvenKit.Core.Interfaces;

namespace WolvenKit.Views.Others;

/// <summary>
/// Helix's viewport, safe when Direct3D fails: Helix then drops its render host, but a click still hit-tests the view
/// cube with no render context and throws (issue #2996: Linux / Proton, where the D3D11 to D3D9Ex to WPF image interop
/// isn't supported). Here a click does nothing until a host renders again, the viewport says what failed in a few
/// words, and the error goes to the log once; the graphics adapter it renders with is logged once too.
/// </summary>
public class WolvenKitViewport3DX : Viewport3DX
{
    /// <summary>The modes (swap chain or not) whose adapter was logged since a preview last switched to them.</summary>
    private static readonly bool[] s_adapterLogged = new bool[2];
    private readonly ISettingsManager? _settings = Locator.Current.GetService<ISettingsManager>();
    private bool _reported;
    private AppViewModel? _app;

    public WolvenKitViewport3DX()
    {
        // render to its own window, without the D3D9Ex / WPF image interop Wine may lack (set before the template)
        SetCurrentValue(EnableSwapChainRenderingProperty, _settings?.UseSwapChainRendering == true);

        RenderExceptionOccurred += (_, e) =>
        {
            Report(e.Exception);

            // instead of the whole exception in the viewport (Helix's text when nobody handles it)
            SetCurrentValue(MessageTextProperty, "3D preview can't render: Direct3D 11 failed (see the log).\n" +
                (IsWine ? WineHint : "Try Settings > Display > render to their own window (swap chain)."));
            e.Handled = true;
        };
        OnRendered += (_, _) => LogAdapter();

        // while shown: follows the setting (a preview that stays open, File Information's, switches too), and in
        // swap chain mode hides under the home page (settings) or a dialog, which its own window would draw over
        Loaded += (_, _) =>
        {
            if (_app is null && Locator.Current.GetService<AppViewModel>() is { } app)
            {
                _app = app;
                _app.PropertyChanged += OnAppPropertyChanged;
            }

            if (_settings is not null)
            {
                _settings.PropertyChanged -= OnSettingsChanged;
                _settings.PropertyChanged += OnSettingsChanged;
            }

            FollowSetting();
            UpdateCovered();
        };
        Unloaded += (_, _) =>
        {
            if (_app is not null)
            {
                _app.PropertyChanged -= OnAppPropertyChanged;
                _app = null;
            }

            if (_settings is not null)
            {
                _settings.PropertyChanged -= OnSettingsChanged;
            }
        };
    }

    private void OnAppPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppViewModel.IsOverlayShown) or nameof(AppViewModel.IsDialogShown))
        {
            Dispatcher.BeginInvoke(new Action(UpdateCovered));
        }
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ISettingsManager.UseSwapChainRendering))
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                FollowSetting();
                UpdateCovered();
            }));
        }
    }

    /// <summary>Switches the render host when the setting differs from how this preview renders.</summary>
    private void FollowSetting()
    {
        var wanted = _settings?.UseSwapChainRendering == true;
        if (wanted == EnableSwapChainRendering || Template is null)
        {
            return;
        }

        SetCurrentValue(EnableSwapChainRenderingProperty, wanted);

        // Helix builds its render host when the template is applied: again, now in the other mode
        OnApplyTemplate();
        s_adapterLogged[wanted ? 1 : 0] = false;
    }

    private void UpdateCovered() =>
        SetCurrentValue(VisibilityProperty,
            EnableSwapChainRendering && _app is { IsOverlayShown: true } or { IsDialogShown: true }
                ? Visibility.Hidden
                : Visibility.Visible);

    /// <summary>Whether Direct3D renders here: false after a render error (Helix removed its host).</summary>
    public bool CanRender => RenderContext is not null;

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        if (!CanRender)
        {
            return;
        }

        base.OnPreviewMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!CanRender)
        {
            return;
        }

        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (!CanRender)
        {
            return;
        }

        base.OnMouseUp(e);
    }

    private void Report(Exception exception)
    {
        if (_reported)
        {
            return;
        }

        _reported = true;
        var logger = Locator.Current.GetService<ILoggerService>();
        logger?.Error("The 3D preview can't render (Direct3D 11 failed)." + (IsWine ? " " + WineHint : ""));
        logger?.Error(exception);
    }

    /// <summary>
    /// Under Wine / Proton: its own d3dcompiler_47 lacks parts of shader reflection (GetMinFeatureLevel: E_NOTIMPL,
    /// issue #2996), so Helix can't load its shaders; Microsoft's, installed with protontricks, has them.
    /// </summary>
    private const string WineHint =
        "Running under Wine / Proton: install Microsoft's shader compiler into the prefix " +
        "(protontricks <appid> d3dcompiler_47) and use DXVK.";

    /// <summary>Whether WolvenKit runs under Wine (Proton included): it keeps its settings under this key.</summary>
    private static bool IsWine => s_isWine ??= DetectWine();

    private static bool? s_isWine;

    private static bool DetectWine()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Wine");
            return key is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Once per mode (and again after the setting changes), after a frame rendered: the adapter and Direct3D level,
    /// for reports of preview issues.
    /// </summary>
    private void LogAdapter()
    {
        var mode = EnableSwapChainRendering ? 1 : 0;
        if (s_adapterLogged[mode] || EffectsManager?.Device is not { } device)
        {
            return;
        }

        s_adapterLogged[mode] = true;
        try
        {
            using var dxgiDevice = device.QueryInterface<SharpDX.DXGI.Device>();
            using var adapter = dxgiDevice.Adapter;
            Locator.Current.GetService<ILoggerService>()?.Info(
                $"3D previews render with {adapter.Description.Description.TrimEnd('\0')} ({device.FeatureLevel}" +
                (EnableSwapChainRendering ? ", swap chain)" : ")"));
        }
        catch (SharpDX.SharpDXException)
        {
            // only for the log
        }
    }
}
