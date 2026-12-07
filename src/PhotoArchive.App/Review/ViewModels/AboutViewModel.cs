using System.Windows.Input;
using PhotoArchive.Core;

namespace PhotoArchive.App.Review;

public sealed class AboutViewModel(Action close)
{
    public string ProductName => ProductIdentity.Name;
    public string Publisher => ProductIdentity.Publisher;
    public string Version => ApplicationVersion.Current;
    public ICommand CloseCommand { get; } = new RelayCommand(_ => close());
}
