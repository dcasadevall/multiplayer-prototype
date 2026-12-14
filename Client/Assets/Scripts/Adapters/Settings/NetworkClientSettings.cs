using System;
using UnityEngine;

namespace Adapters.Settings
{
    /// <summary>
    /// Because of how appsettings work on .net core, we need to create a separate class for the client
    /// if we want to serialize it as a ScriptableObject.
    /// </summary>
    [Serializable]
    public class NetworkClientSettings
    {
        /// <summary>
        /// Server address for the game server.
        /// Defaults to 0.0.0.0 to listen on all available network interfaces, which is required for containerized deployments.
        /// For fly.io, you need to use "fly-global-services" on the server since,
        /// and [your-app-name].fly.dev on the client side.
        /// </summary>
        [SerializeField]
        private string _serverAddress = "multiplayer-prototype.fly.dev";
        public string ServerAddress => _serverAddress;

        /// <summary>
        /// Port number for the server to listen on.
        /// In a real application, this should be configurable and not hardcoded,
        /// but for simplicity, we use a constant here.
        /// </summary>
        [SerializeField]
        private int _serverPort = 9050;
        public int ServerPort => _serverPort;

        /// <summary>
        /// WebSocket endpoint used by browser builds, which cannot open UDP sockets.
        /// Served by the game server on the same host over TLS (Fly maps 443 to it).
        /// </summary>
        [SerializeField]
        private string _webSocketUrl = "wss://multiplayer-prototype.fly.dev/ws";
        public string WebSocketUrl => _webSocketUrl;

        /// <summary>
        /// Forces the WebSocket transport on platforms that could use UDP.
        /// WebGL always uses WebSocket regardless of this flag; this is for testing the
        /// browser path from the editor or a desktop build.
        /// </summary>
        [SerializeField]
        private bool _forceWebSocketTransport;
        public bool ForceWebSocketTransport => _forceWebSocketTransport;

        /// <summary>
        /// Secret key used to connect to the server.
        /// This would be stored as a deployment secret in a real application.
        /// </summary>
        [SerializeField]
        private string _netSecret = "your-secret-key"; 
        public string NetSecret => _netSecret;
    }
}