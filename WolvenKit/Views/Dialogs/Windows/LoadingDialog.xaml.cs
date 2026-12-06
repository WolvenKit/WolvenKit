using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;

namespace WolvenKit.Views.Dialogs.Windows;

public partial class LoadingDialog
{
    private readonly Func<Task> _operation;
    private readonly TaskCompletionSource _completion = new();
    private bool _canClose;

    public LoadingDialog(string message, Func<Task> operation)
    {
        InitializeComponent();
        MessageText.Text = message;
        _operation = operation;
        ContentRendered += OnContentRendered;
        Closing += OnClosing;
    }

    public Task Completion => _completion.Task;

    private async void OnContentRendered(object sender, EventArgs e)
    {
        ContentRendered -= OnContentRendered;
        Exception error = null;
        try
        {
            await _operation();
        }
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            _canClose = true;
            Close();
        }

        if (error is null)
        {
            _completion.TrySetResult();
        }
        else
        {
            _completion.TrySetException(error);
        }
    }

    private void OnClosing(object sender, CancelEventArgs e) => e.Cancel = !_canClose;
}
