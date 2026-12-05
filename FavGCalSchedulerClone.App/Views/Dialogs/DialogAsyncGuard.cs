using System.Diagnostics;
using System.Windows;

namespace FavGCalSchedulerClone.App.Views.Dialogs;

internal static class DialogAsyncGuard
{
    public static async void Run(Window owner, Func<Task> action, string operation)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Dialog action failed ({ex.GetType().Name}).");
            MessageBox.Show(
                owner,
                "操作に失敗しました。入力内容や接続状態を確認して、もう一度お試しください。",
                $"{operation}エラー",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }
}
