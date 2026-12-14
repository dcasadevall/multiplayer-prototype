namespace Server.Networking
{
    /// <summary>
    /// Where the HTTP/WebSocket listener binds. Fly (and Heroku before it) hand the port over
    /// via the PORT environment variable; 8080 is the fly.toml internal port.
    /// </summary>
    public sealed class WebSocketServerSettings
    {
        public const int DefaultPort = 8080;

        public int Port { get; init; } = DefaultPort;

        /// <summary>Path that upgrades to a WebSocket. Everything else answers the health check.</summary>
        public string Path { get; init; } = "/ws";

        public static WebSocketServerSettings FromEnvironment()
        {
            var envPort = Environment.GetEnvironmentVariable("PORT");
            var port = int.TryParse(envPort, out var parsed) ? parsed : DefaultPort;
            return new WebSocketServerSettings { Port = port };
        }
    }
}
