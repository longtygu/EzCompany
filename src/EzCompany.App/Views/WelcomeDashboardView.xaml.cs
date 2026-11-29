using System.Windows;
using System.Windows.Controls;
using EzCompany.App.ViewModels;
using EzCompany.Core.Data.Entities;
using EzCompany.Core.Ui;
using Microsoft.Extensions.DependencyInjection;

namespace EzCompany.App.Views;

public partial class WelcomeDashboardView : UserControl
{
    private readonly WelcomeDashboardViewModel _viewModel;
    private readonly IServiceProvider _services;

    public WelcomeDashboardView(WelcomeDashboardViewModel viewModel, IServiceProvider services)
    {
        _viewModel = viewModel;
        _services = services;
        DataContext = viewModel;
        InitializeComponent();

        viewModel.RefreshRequested += (_, _) =>
        {
            Dispatcher.InvokeAsync(() =>
                viewModel.RefreshAsync().SafeFireAndForget(context: "WelcomeDashboardView.RefreshRequested"));
        };
        viewModel.OpenTimelineEditorRequested += (_, plan) =>
            OpenTimelineEditorWindowAsync(plan).SafeFireAndForget(context: "WelcomeDashboardView.OpenTimeline");
        ParallelTimeline.SizeChanged += (_, e) => _viewModel.UpdateTimelineViewportWidth(e.NewSize.Width);
        Loaded += (_, _) =>
            viewModel.RefreshAsync().SafeFireAndForget(context: "WelcomeDashboardView.Loaded");
    }

    private void ParallelTimeline_PlanClicked(object? sender, TimelinePlanEntity plan) =>
        OpenTimelineEditorWindowAsync(plan).SafeFireAndForget(context: "WelcomeDashboardView.PlanClicked");

    private async Task OpenTimelineEditorWindowAsync(TimelinePlanEntity? plan)
    {
        TimelineEditorWindow win = _services.GetRequiredService<TimelineEditorWindow>();
        if (Application.Current?.MainWindow is not null)
        {
            win.Owner = Application.Current.MainWindow;
        }

        if (win.DataContext is TimelineEditorViewModel editorVm)
        {
            editorVm.PlansChanged += (_, _) =>
                _viewModel.RefreshAsync().SafeFireAndForget(context: "WelcomeDashboardView.PlansChanged");
        }

        win.Closed += (_, _) =>
            _viewModel.RefreshAsync().SafeFireAndForget(context: "WelcomeDashboardView.EditorClosed");
        await win.InitializeAsync(plan);
        win.Show();
    }
}
