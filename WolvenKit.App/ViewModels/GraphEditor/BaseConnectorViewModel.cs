using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;

namespace WolvenKit.App.ViewModels.GraphEditor.Nodes;

public abstract partial class BaseConnectorViewModel : ObservableObject
{
    [ObservableProperty]
    private Point _anchor;

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private string _subtitle = "";

    [ObservableProperty]
    private bool _isVisible = true;

    public string Name { get; }
    public string Title { get; }
    public uint OwnerId { get; private set; }

    public BaseConnectorViewModel(string name, string title, uint ownerId)
    {
        Name = name;
        Title = title;
        OwnerId = ownerId;
    }

    internal void UpdateOwnerId(uint ownerId) => OwnerId = ownerId;
}
