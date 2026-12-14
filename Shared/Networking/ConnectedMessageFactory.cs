using System;
using Shared.Networking.Messages;
using Shared.Replication;
using Shared.Settings;

namespace Shared.Networking
{
    /// <summary>
    /// Builds the <see cref="ConnectedMessage"/> a server sends to a freshly connected peer.
    /// Shared by every server transport so the handshake payload is identical over UDP and WebSocket.
    /// </summary>
    public sealed class ConnectedMessageFactory
    {
        private readonly IWorldSnapshotProvider _worldSnapshotProvider;
        private readonly IComponentSerializer _componentSerializer;
        private readonly ComponentTypeRegistry _componentTypeRegistry;
        private readonly PlayerSettings _playerSettings;
        private readonly ProjectileSettings _projectileSettings;
        private readonly BotSettings _botSettings;
        private readonly SimulationSettings _simulationSettings;

        public ConnectedMessageFactory(IWorldSnapshotProvider worldSnapshotProvider,
            IComponentSerializer componentSerializer,
            ComponentTypeRegistry componentTypeRegistry,
            PlayerSettings playerSettings,
            ProjectileSettings projectileSettings,
            BotSettings botSettings,
            SimulationSettings simulationSettings)
        {
            _worldSnapshotProvider = worldSnapshotProvider;
            _componentSerializer = componentSerializer;
            _componentTypeRegistry = componentTypeRegistry;
            _playerSettings = playerSettings;
            _projectileSettings = projectileSettings;
            _botSettings = botSettings;
            _simulationSettings = simulationSettings;
        }

        public ConnectedMessage Create(int peerId)
        {
            return new ConnectedMessage
            {
                PeerId = peerId,
                ConnectionTime = DateTime.UtcNow,
                InitialWorldSnapshot = new WorldDeltaMessage(_componentSerializer, _componentTypeRegistry)
                {
                    Deltas = _worldSnapshotProvider.ProduceEntitySnapshot()
                },
                Settings = new SettingsMessage
                {
                    PlayerSettings = _playerSettings,
                    ProjectileSettings = _projectileSettings,
                    BotSettings = _botSettings,
                    SimulationSettings = _simulationSettings
                }
            };
        }
    }
}
