using CortexCommand.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using System.Windows;

namespace CortexCommand.WPF
{
    /// <summary>
    /// Interaction logic for the WPF Window that hosts the Blazor WebView.
    /// </summary>
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            var serviceCollection = new ServiceCollection();

            // 1. Add WPF-specific Blazor WebView support
            serviceCollection.AddWpfBlazorWebView();

            // 2. Register shared services from the Core project
            ConfigureSharedServices(serviceCollection);

            InitializeComponent();

            // 3. Assign the built ServiceProvider to the WebView
            blazorWebView.Services = serviceCollection.BuildServiceProvider();

            // 4. Set the root component type from the RCL
            // Ensure CortexCommand.RCL.Routes exists in your Razor Class Library
            rootComponent.ComponentType = typeof(CortexCommand.RCL.Routes);
        }

        /// <summary>
        /// Configures services that are shared between the Web and WPF versions.
        /// These services should reside in the CortexCommand.Core project.
        /// </summary>
        private void ConfigureSharedServices(IServiceCollection services)
        {
            // Register the storage provider (Filesystem for WPF)
            services.AddScoped<IStorageProvider, ServerFileStorageProvider>();

            // Register generic database services for entities
            services.AddScoped(typeof(DatabaseService<>));
            services.AddSingleton<CortexGRBLService>(sp => new CortexGRBLService("ws://localhost:7125"));
            // Register the Moonraker communication service
            services.AddScoped(sp => new MoonrakerService("127.0.0.1"));

            // Enable developer tools for debugging the WebView in DEBUG mode
#if DEBUG
            services.AddBlazorWebViewDeveloperTools();
#endif
        }
    }
}