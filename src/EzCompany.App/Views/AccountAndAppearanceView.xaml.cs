using System.Windows;
using System.Windows.Controls;
using EzCompany.App.ViewModels;
using EzCompany.Core.Ui;

namespace EzCompany.App.Views;

public partial class AccountAndAppearanceView : UserControl
{
    public AccountAndAppearanceView(AccountAndAppearanceViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        Loaded += (_, _) => viewModel.LoadAllAsync().SafeFireAndForget(context: "AccountAndAppearanceView.Loaded");
    }

    private AccountAndAppearanceViewModel ViewModel => (AccountAndAppearanceViewModel)DataContext;

    private void SaveCredentialsButton_Click(object sender, RoutedEventArgs e)
    {
        SaveCredentialsCoreAsync().SafeFireAndForget(context: "AccountAndAppearanceView.SaveCredentials");
    }

    private async Task SaveCredentialsCoreAsync()
    {
        await ViewModel.ChangeCredentialsAsync(
            CurrentPasswordBox.Password,
            NewPasswordBox.Password,
            ConfirmPasswordBox.Password);

        CurrentPasswordBox.Password = string.Empty;
        NewPasswordBox.Password = string.Empty;
        ConfirmPasswordBox.Password = string.Empty;
    }
}
