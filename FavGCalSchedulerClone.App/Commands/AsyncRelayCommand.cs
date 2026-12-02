using System.Diagnostics;
using System.Windows.Input;

namespace FavGCalSchedulerClone.App.Commands;

public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<Task> _execute;
    private readonly Func<bool>? _canExecute;
    private readonly Func<Exception, Task>? _onException;
    private bool _isRunning;

    public AsyncRelayCommand(Func<Task> execute, Func<bool>? canExecute = null, Func<Exception, Task>? onException = null)
    {
        _execute = execute;
        _canExecute = canExecute;
        _onException = onException;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => !_isRunning && (_canExecute?.Invoke() ?? true);

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter))
        {
            return;
        }

        try
        {
            _isRunning = true;
            RaiseCanExecuteChanged();
            await _execute();
        }
        catch (OperationCanceledException)
        {
            // A user-initiated cancellation is a normal command outcome.
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Async command failed ({ex.GetType().Name}).");
            if (_onException is not null)
            {
                try
                {
                    await _onException(ex);
                }
                catch (Exception handlerException)
                {
                    Debug.WriteLine($"Async command error handler failed ({handlerException.GetType().Name}).");
                }
            }
        }
        finally
        {
            _isRunning = false;
            RaiseCanExecuteChanged();
        }
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
