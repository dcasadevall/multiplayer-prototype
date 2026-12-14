using Microsoft.Extensions.DependencyInjection;
using Shared.Networking;
using Shared.Networking.WebSockets;

namespace Adapters.Networking
{
    public static class WebSocketClientExtensions
    {
        /// <summary>
        /// Registers the WebSocket client transport and, when <paramref name="useWebSocket"/> is set,
        /// makes it the <see cref="INetworkingClient"/> the game resolves. Registered after
        /// RegisterNetLibTypes so this overrides the UDP client.
        /// </summary>
        public static void RegisterWebSocketClientTypes(this IServiceCollection services, bool useWebSocket)
        {
            services.AddSingleton<IWebSocketClientFactory, UnityWebSocketClientFactory>();
            services.AddSingleton<WebSocketNetworkingClient>();

            if (!useWebSocket)
            {
                return;
            }

            services.AddSingleton<INetworkingClient>(sp => sp.GetRequiredService<WebSocketNetworkingClient>());
            services.AddSingleton<System.IDisposable>(sp => sp.GetRequiredService<WebSocketNetworkingClient>());
        }
    }
}
