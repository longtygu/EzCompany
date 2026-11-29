using System.Windows;
using System.Windows.Input;
using EzCompany.App.Controls;
using EzCompany.App.Services;
using EzCompany.App.ViewModels;
using EzCompany.Core.Ui;
using Microsoft.Extensions.DependencyInjection;

namespace EzCompany.App.Views;

public partial class MainWindow : EzFluentWindow
{
    private readonly IServiceProvider _services;

    public MainWindow(
        MainWindowViewModel viewModel,
        IServiceProvider services,
        AppearanceSettingsService appearance)
    {
        _services = services;
        DataContext = viewModel;
        InitializeComponent();
        appearance.ApplyToWindow(this);

        viewModel.AuthenticationCompleted += OnAuthenticationCompleted;
        viewModel.LanPeersRefreshRequested += (_, _) =>
        {
            Dispatcher.InvokeAsync(() => viewModel.RefreshDiscoveredDirectors());
        };
        Loaded += (_, _) =>
            InitializeLoadedAsync(viewModel, appearance).SafeFireAndForget(context: "MainWindow.Loaded", onError: ReportError);
    }

    private MainWindowViewModel ViewModel => (MainWindowViewModel)DataContext;

    private async Task InitializeLoadedAsync(MainWindowViewModel viewModel, AppearanceSettingsService appearance)
    {
        appearance.ApplyToWindow(this);
        await viewModel.LoadStateAsync();
        if (viewModel.IsInitialized && !viewModel.IsRecoveryMode)
        {
            if (string.IsNullOrWhiteSpace(viewModel.LoginUsername))
            {
                LoginUsernameBox.Focus();
            }
            else
            {
                OfflineLoginPasswordBox.Focus();
            }
        }
    }

    private void ReportError(Exception ex)
    {
        ViewModel.IsError = true;
        ViewModel.StatusMessage = $"Lỗi: {ex.Message}";
    }

    private void OfflineLoginInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool isEnter = e.Key == Key.Enter ||
                       (e.Key == Key.ImeProcessed && e.ImeProcessedKey == Key.Enter);
        if (!isEnter || ViewModel.IsBusy)
        {
            return;
        }

        e.Handled = true;
        if (ReferenceEquals(sender, LoginUsernameBox) && string.IsNullOrEmpty(OfflineLoginPasswordBox.Password))
        {
            OfflineLoginPasswordBox.Focus();
            return;
        }

        ViewModel.ExecuteOfflineLoginAsync(OfflineLoginPasswordBox.Password)
            .SafeFireAndForget(context: "MainWindow.OfflineLoginKeyDown", onError: ReportError);
    }

    private void GenesisSubmitButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ExecuteGenesisAsync(
                GenesisLoginPasswordBox.Password,
                GenesisRecoveryPasswordBox.Password)
            .SafeFireAndForget(context: "MainWindow.GenesisSubmit", onError: ReportError);
    }

    private void RestoreSubmitButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ExecuteRestoreDirectorAsync(
                RestoreRecoveryPasswordBox.Password,
                RestoreLoginPasswordBox.Password)
            .SafeFireAndForget(context: "MainWindow.RestoreSubmit", onError: ReportError);
    }

    private void OfflineLoginButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ExecuteOfflineLoginAsync(OfflineLoginPasswordBox.Password)
            .SafeFireAndForget(context: "MainWindow.OfflineLogin", onError: ReportError);
    }

    private void JoinLanButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ExecuteJoinLanAsync(LanLoginPasswordBox.Password)
            .SafeFireAndForget(context: "MainWindow.JoinLan", onError: ReportError);
    }

    private void EmployeeResetSubmitButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ExecuteEmployeePasswordResetAsync(
                EmployeeResetNewPasswordBox.Password,
                EmployeeResetConfirmPasswordBox.Password)
            .SafeFireAndForget(context: "MainWindow.EmployeeReset", onError: ReportError);
    }

    private void DirectorRecoverAccountSubmitButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ExecuteDirectorAccountRecoveryAsync(
                DirectorRecoverKitPasswordBox.Password,
                DirectorRecoverNewPasswordBox.Password,
                DirectorRecoverConfirmPasswordBox.Password)
            .SafeFireAndForget(context: "MainWindow.DirectorRecover", onError: ReportError);
    }

    private void OnAuthenticationCompleted(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            WorkspaceWindow workspace = _services.GetRequiredService<WorkspaceWindow>();
            if (Application.Current is not null)
            {
                Application.Current.MainWindow = workspace;
            }

            workspace.Show();
            Close();
        });
    }
}
