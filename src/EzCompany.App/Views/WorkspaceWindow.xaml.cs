using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using EzCompany.App.Controls;
using EzCompany.App.Services;
using EzCompany.App.ViewModels;
using EzCompany.Core.Data;
using EzCompany.Core.Data.Entities;
using EzCompany.Core.LanAgent.Collaboration;
using EzCompany.Core.Telemetry;
using EzCompany.Core.Ui;
using Microsoft.Extensions.DependencyInjection;

namespace EzCompany.App.Views;

public partial class WorkspaceWindow : EzFluentWindow
{
    private readonly IServiceProvider _services;
    private readonly IWorkspaceWindowAccessor _windowAccessor;
    private readonly AppearanceSettingsService _appearance;
    private readonly ChatNotificationPopupService _chatPopupService;
    private readonly ChatDockCoordinator _chatDockCoordinator;
    private readonly SystemTrayService _trayService;
    private readonly TaskDeadlineReminderService _reminderService;
    private readonly HrAttendanceService _hrService;
    private readonly LanCollaborationClient _collabClient;
    private readonly DispatcherTimer _reminderTimer;
    private EventHandler<Guid>? _popupOpenHandler;
    private bool _isExplicitExit;
    private bool _isLoggingOut;
    private bool _shownTrayBalloon;
    private bool _isQuickSearchOpen;

    public WorkspaceWindow(
        WorkspaceWindowViewModel viewModel,
        IServiceProvider services,
        IWorkspaceWindowAccessor windowAccessor,
        AppearanceSettingsService appearance,
        ChatNotificationPopupService chatPopupService,
        ChatDockCoordinator chatDockCoordinator,
        SystemTrayService trayService,
        TaskDeadlineReminderService reminderService,
        HrAttendanceService hrService,
        LanCollaborationClient collabClient)
    {
        _services = services;
        _windowAccessor = windowAccessor;
        _appearance = appearance;
        _chatPopupService = chatPopupService;
        _chatDockCoordinator = chatDockCoordinator;
        _trayService = trayService;
        _reminderService = reminderService;
        _hrService = hrService;
        _collabClient = collabClient;
        DataContext = viewModel;
        InitializeComponent();
        appearance.ApplyToWindow(this);
        PreviewKeyDown += WorkspaceWindow_PreviewKeyDown;

        _reminderTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _reminderTimer.Tick += (_, _) =>
            _reminderService.CheckAndNotifyAsync().SafeFireAndForget(context: "WorkspaceWindow.ReminderTick");

        void RestoreWindow()
        {
            Dispatcher.Invoke(() =>
            {
                if (!IsVisible) Show();
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
            });
        }

        void OnTrayOpen(object? s, EventArgs e) => RestoreWindow();
        void OnTrayChat(object? s, EventArgs e)
        {
            RestoreWindow();
            Dispatcher.Invoke(() => viewModel.OpenNavigationItem("core.chat"));
        }

        void OnTrayCheckIn(object? s, EventArgs e)
        {
            Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    AttendanceRecordEntity rec = await _hrService.CheckInTodayAsync();
                    _ = await _collabClient.PushAttendanceToDirectorsAsync(rec);
                    _trayService.ShowBalloon("Ez Company — Chấm công", $"Đã check-in lúc {rec.CheckInUtc?.ToLocalTime():HH:mm}");
                }
                catch
                {
                }
            });
        }

        void OnTrayExit(object? s, EventArgs e)
        {
            Dispatcher.Invoke(() =>
            {
                _isExplicitExit = true;
                Close();
            });
        }

        _trayService.OpenMainWindowRequested += OnTrayOpen;
        _trayService.OpenChatRequested += OnTrayChat;
        _trayService.QuickCheckInRequested += OnTrayCheckIn;
        _trayService.ExitRequested += OnTrayExit;

        viewModel.PolicyRefreshRequested += (_, _) =>
        {
            Dispatcher.Invoke(() => viewModel.RebuildNavigation());
        };

        viewModel.LogoRefreshRequested += (_, _) =>
        {
            Dispatcher.InvokeAsync(() =>
                viewModel.RefreshCompanyLogoAsync().SafeFireAndForget(context: "WorkspaceWindow.LogoRefresh"));
        };

        viewModel.LogoutRequested += (_, _) =>
        {
            Dispatcher.Invoke(() =>
            {
                _isLoggingOut = true;
                _chatPopupService.CloseAllPopups();
                MainWindow main = _services.GetRequiredService<MainWindow>();
                if (Application.Current is not null)
                {
                    Application.Current.MainWindow = main;
                }

                main.Show();
                Close();
            });
        };

        _popupOpenHandler = (_, convId) =>
        {
            Dispatcher.InvokeAsync(() =>
            {
                RestoreWindow();
                viewModel.OpenChatConversationAsync(convId)
                    .SafeFireAndForget(context: "WorkspaceWindow.PopupOpenChat");
            });
        };
        _chatPopupService.OpenChatConversationRequested += _popupOpenHandler;

        Loaded += (_, _) =>
        {
            InitializeWorkspaceLoadedAsync(viewModel, appearance)
                .SafeFireAndForget(context: "WorkspaceWindow.Loaded");
        };

        Closing += OnWorkspaceClosing;

        Closed += (_, _) =>
        {
            _reminderTimer.Stop();
            _trayService.OpenMainWindowRequested -= OnTrayOpen;
            _trayService.OpenChatRequested -= OnTrayChat;
            _trayService.QuickCheckInRequested -= OnTrayCheckIn;
            _trayService.ExitRequested -= OnTrayExit;
            _trayService.Dispose();

            if (_popupOpenHandler is not null)
            {
                _chatPopupService.OpenChatConversationRequested -= _popupOpenHandler;
            }
            _chatDockCoordinator.CloseDetachedWindowOnShutdown();
            _chatPopupService.CloseAllPopups();
            _windowAccessor.UnregisterWindow(this);
        };
    }

    private async Task InitializeWorkspaceLoadedAsync(
        WorkspaceWindowViewModel viewModel,
        AppearanceSettingsService appearance)
    {
        appearance.ApplyToWindow(this);
        _windowAccessor.RegisterWindow(this);
        _trayService.Attach(this);
        _reminderTimer.Start();
        await _reminderService.CheckAndNotifyAsync();
        await viewModel.InitializeWorkspaceAsync();
    }

    private void WorkspaceWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            OpenQuickSearchDialog();
        }
    }

    private void QuickSearchButton_Click(object sender, RoutedEventArgs e)
    {
        OpenQuickSearchDialog();
    }

    private void OpenQuickSearchDialog()
    {
        if (_isQuickSearchOpen)
        {
            return;
        }

        _isQuickSearchOpen = true;
        try
        {
            QuickSearchWindow win = _services.GetRequiredService<QuickSearchWindow>();
            win.Owner = this;
            if (win.ShowDialog() == true && win.SelectedResult is { } item &&
                DataContext is WorkspaceWindowViewModel viewModel)
            {
                if (item.ChatConversationId is Guid convId)
                {
                    viewModel.OpenChatConversationAsync(convId)
                        .SafeFireAndForget(context: "WorkspaceWindow.QuickSearchChat");
                }
                else
                {
                    viewModel.OpenNavigationItem(item.NavigationKey);
                }
            }
        }
        finally
        {
            _isQuickSearchOpen = false;
        }
    }

    private void OnWorkspaceClosing(object? sender, CancelEventArgs e)
    {
        if (_isExplicitExit || _isLoggingOut || !_appearance.Current.MinimizeToTrayOnClose)
        {
            return;
        }

        e.Cancel = true;
        Hide();
        if (!_shownTrayBalloon)
        {
            _shownTrayBalloon = true;
            _trayService.ShowBalloon("Ez Company", "Ứng dụng đang chạy nền ở khay hệ thống để nhận tin nhắn & việc mới.");
        }
    }
}
