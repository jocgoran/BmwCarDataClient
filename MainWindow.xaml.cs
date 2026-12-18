using Microsoft.Extensions.DependencyInjection;
using System;
using System.Linq;
using System.Windows;
using ModernWpf.Controls;

namespace BmwCarDataClient
{
    public partial class MainWindow : Window
    {
        public MainWindow(MainViewModel viewModel)
        {
            DataContext = viewModel;
            InitializeComponent();

            // The built-in Settings entry follows the Windows language: use the app language instead.
            void LabelSettings()
            {
                if (MainNavigation.SettingsItem is NavigationViewItem item)
                    item.Content = BmwCarDataClient.Localization.Loc.T("Nav_Settings");
            }
            MainNavigation.Loaded += (_, _) => LabelSettings();
            BmwCarDataClient.Localization.TranslationSource.Instance.PropertyChanged += (_, _) => LabelSettings();
        }

        protected override void OnInitialized(EventArgs e)
        {
            base.OnInitialized(e);

            // Get services from DI container
            var oauthService = App.ServiceProvider.GetRequiredService<BmwOAuthService>();
            var restService = App.ServiceProvider.GetRequiredService<BmwRestService>();
            var mqttService = App.ServiceProvider.GetRequiredService<BmwMqttService>();

            // Set DataContext with ViewModel
            if (DataContext is MainViewModel viewModel)
            {
                viewModel.InitializeServices(oauthService, restService, mqttService);

                // Guided tour: the view model asks for page changes
                viewModel.NavigateRequested += tag => Dispatcher.Invoke(() => GoToStep(tag));
                viewModel.LoginCompleted += () => Dispatcher.Invoke(MarkLoginDone);
            }
        }

        private async void MainNavigation_Loaded(object sender, RoutedEventArgs e)
        {
            // Guided tour: step 1 (login) is skipped when a valid session already exists
            var startTag = "Account";
            if (DataContext is MainViewModel viewModel && await viewModel.HasValidSessionAsync())
            {
                MarkLoginDone();
                startTag = "VehicleInfo";
                _ = viewModel.OnSessionRestoredAsync();
            }

            GoToStep(startTag);
        }

        private void MainNavigation_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
        {
            if (args.IsSettingsInvoked)
            {
                NavigateToView("Settings");
            }
            else if (args.InvokedItemContainer?.Tag is string tag)
            {
                NavigateToView(tag);
            }
        }

        /// <summary>Selects the menu step with this tag and shows its page.</summary>
        private void GoToStep(string tag)
        {
            var item = FindMenuItem(tag);
            if (item != null) MainNavigation.SelectedItem = item;
            NavigateToView(tag);
        }

        /// <summary>Step 1 shows a check mark once the user is logged in.</summary>
        private void MarkLoginDone()
        {
            var item = FindMenuItem("Account");
            if (item != null) item.Icon = new SymbolIcon(Symbol.Accept);
        }

        private NavigationViewItem? FindMenuItem(string tag) =>
            MainNavigation.MenuItems.OfType<NavigationViewItem>()
                .FirstOrDefault(i => (i.Tag as string) == tag);

        private void NavigateToView(string viewTag)
        {
            // Frame does not automatically inherit DataContext, so we pass it explicitly
            switch (viewTag)
            {
                case "Dashboard":
                    ContentFrame.Navigate(new Views.DashboardView { DataContext = this.DataContext });
                    break;
                case "VehicleInfo":
                    ContentFrame.Navigate(new Views.VehicleInfoView { DataContext = this.DataContext });
                    break;
                case "Containers":
                    ContentFrame.Navigate(new Views.ContainersView { DataContext = this.DataContext });
                    break;
                case "Account":
                    ContentFrame.Navigate(new Views.AccountView { DataContext = this.DataContext });
                    break;
                case "Settings":
                    ContentFrame.Navigate(new Views.SettingsView { DataContext = new ViewModels.SettingsViewModel() });
                    break;
            }
        }
    }
}
