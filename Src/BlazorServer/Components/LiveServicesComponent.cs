using Dilan.GrpcServiceDiscovery.BlazorServer.Data;
using Dilan.GrpcServiceDiscovery.Grpc;
using Microsoft.AspNetCore.Components;

namespace Dilan.GrpcServiceDiscovery.BlazorServer.Components
{
    /// <summary>
    /// Base of the pages that show the registered services and refresh themselves when they change.
    /// </summary>
    public abstract class LiveServicesComponent : ComponentBase, IDisposable
    {
        /// <summary>
        /// Redraws relative times ("5 min ago") even when no service changes.
        /// </summary>
        private Timer? _clock;

        /// <summary>
        /// Registry of services.
        /// </summary>
        [Inject]
        protected ServiceDiscoveryService Service { get; set; } = default!;

        /// <summary>
        /// Current services ordered by name, scope and address.
        /// </summary>
        protected IEnumerable<ServiceModel> Services => Service.ServiceDictionary.Values
            .OrderBy(n => n.ServiceName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(n => n.Scope, StringComparer.OrdinalIgnoreCase)
            .ThenBy(n => n.Id, StringComparer.Ordinal);

        /// <inheritdoc />
        protected override void OnInitialized()
        {
            Service.ServiceModelListChanged += OnServiceModelListChanged;
            _clock = new Timer(_ => Refresh(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        }

        /// <summary>
        /// Unsubscribes, otherwise the singleton service would keep every closed page alive.
        /// </summary>
        public void Dispose()
        {
            Service.ServiceModelListChanged -= OnServiceModelListChanged;
            _clock?.Dispose();
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Badge style of a health state.
        /// </summary>
        protected static string BadgeClass(EnumServiceHealth health) => health switch
        {
            EnumServiceHealth.Healthy => "badge badge-ok",
            EnumServiceHealth.Unhealthy => "badge badge-bad",
            EnumServiceHealth.Starting => "badge badge-warn",
            _ => "badge badge-off"
        };

        /// <summary>
        /// Short description of how long ago something happened.
        /// </summary>
        protected static string Ago(DateTimeOffset moment)
        {
            var elapsed = DateTimeOffset.Now - moment;

            return elapsed.TotalSeconds < 10 ? "just now"
                : elapsed.TotalMinutes < 1 ? $"{(int)elapsed.TotalSeconds} s ago"
                : elapsed.TotalHours < 1 ? $"{(int)elapsed.TotalMinutes} min ago"
                : elapsed.TotalDays < 1 ? $"{(int)elapsed.TotalHours} h ago"
                : $"{(int)elapsed.TotalDays} d ago";
        }

        /// <summary>
        /// Raised from server threads: redraw inside the circuit context.
        /// </summary>
        private void OnServiceModelListChanged(object? sender, EventArgs e) => Refresh();

        /// <summary>
        /// Requests a new render.
        /// </summary>
        private void Refresh() => _ = InvokeAsync(StateHasChanged);
    }
}
