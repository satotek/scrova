using System.Windows.Input;

namespace Scrova;

/// <summary>Minimal <see cref="ICommand"/> wrapper for tray icon click bindings.</summary>
internal sealed class DelegateCommand(Action execute) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add { }
        remove { }
    }

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter) => execute();
}
