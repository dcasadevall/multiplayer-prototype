using Shared.Networking;
using Shared.Damage;
using Shared.ECS.Archetypes;
using Shared.ECS.Entities;
using Shared.Logging;
using Shared.Respawn;
using Shared.Scheduling;
using Shared.ECS.Components;
using Shared.ECS.Simulation;
using Shared.ECS.TickSync;
using Shared.Settings;

namespace Server.Player
{
    /// <summary>
    /// Handles player spawning and cleanup on peer connect/disconnect events.
    /// Listens for network events and creates or destroys player entities accordingly.
    /// </summary>
    public class PlayerSpawnHandler(
        PeerLifecycleEvents peerEvents,
        EntityRegistry entityRegistry,
        PlayerFactory playerFactory,
        ITickSync tickSync,
        PlayerSettings playerSettings,
        SimulationSettings simulationSettings,
        ILogger logger)
        : IInitializable, IDisposable
    {
        /// <summary>
        /// Subscribes to peer connection events.
        /// </summary>
        public void Initialize()
        {
            peerEvents.PeerConnected += OnPeerConnected;
            peerEvents.PeerDisconnected += OnPeerDisconnected;
        }

        /// <summary>
        /// Unsubscribes from peer connection events.
        /// </summary>
        public void Dispose()
        {
            peerEvents.PeerConnected -= OnPeerConnected;
            peerEvents.PeerDisconnected -= OnPeerDisconnected;
        }

        /// <summary>
        /// Handles spawning a player entity when a peer connects.
        /// </summary>
        /// <param name="peerId">The connected peer id (any transport).</param>
        private void OnPeerConnected(int peerId)
        {
            logger.Info(LoggedFeature.Player, "Handling player spawn request from peer {0}", peerId);

            var x = Random.Shared.Next(-3, 3);
            var y = 0;
            var z = Random.Shared.Next(-3, 3);

            try
            {
                var playerEntity = playerFactory.Create(peerId, new System.Numerics.Vector3(x, y, z));

                // Add spawn invulnerability window
                var protectionTicks = playerSettings.PlayerSpawnProtectionDuration.ToNumTicks(simulationSettings.WorldTicksPerSecond);
                playerEntity.AddComponent(new InvulnerableComponent
                {
                    EndsAtTick = tickSync.ServerTick + protectionTicks
                });
                logger.Info(LoggedFeature.Player, "Created player entity {0} for peer {1}", playerEntity.Id, peerId);
            }
            catch (Exception ex)
            {
                logger.Error(LoggedFeature.Player, "Failed to create player entity for client {0}: {1}", peerId, ex.Message);
            }
        }

        /// <summary>
        /// Handles cleanup of player entities when a peer disconnects.
        /// </summary>
        /// <param name="peerId">The disconnected peer id (any transport).</param>
        private void OnPeerDisconnected(int peerId)
        {
            var playerEntity = entityRegistry.GetPlayerEntity(peerId);
            if (playerEntity == null)
            {
                // Check if the player is "despawned" (e.g., dead)
                playerEntity = entityRegistry.GetRespawningPlayer(peerId);
                if (playerEntity == null)
                {
                    logger.Warn(LoggedFeature.Player, "No player entity found for peer {0} on disconnect", peerId);
                    return;
                }
            }

            // Remove the player entity from the registry
            entityRegistry.DestroyEntity(playerEntity.Id);
            logger.Info(LoggedFeature.Player, "Removed player entity {0} for peer {1}", playerEntity.Id, peerId);
        }
    }
}