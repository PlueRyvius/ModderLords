using System;
using System.Collections.Generic;
using Common;
using Common.Messaging;
using Common.Network;
using GameInterface;
using GameInterface.Services.GameState.Messages;
using GameInterface.Services.Players;
using LiteNetLib;
using ModderLords.CompatSync;
using ModderLords.CompatSync.Coop;
using ModderLords.CompatSync.Messages;

// Coop discovers handlers by namespace prefix; see ServerSettingsHandler.
namespace Coop.Core.Client.Services.ModderLordsCompat.Handlers
{
    /// <summary>Player's game: asks for its away summary once the campaign is ready, and hands it to <see cref="AwaySummary"/> to show.</summary>
    public sealed class AwaySummaryClientHandler : IHandler
    {
        public const int ProtocolVersion = 1;

        /// <summary>
        /// Coop's broker holds its subscribers weakly and drops one whose target is gone ("Dropping dead subscriber",
        /// run away1), so the live handler is kept here and subscribes instance methods.
        /// </summary>
        public static AwaySummaryClientHandler? Current { get; private set; }

        private readonly IMessageBroker broker;
        private readonly INetwork network;
        private readonly bool active;

        public AwaySummaryClientHandler(IMessageBroker broker, INetwork network)
        {
            this.broker = broker;
            this.network = network;
            if (!CoopProbe.Present) return;
            active = true;
            broker.Subscribe<CampaignReady>(HandleCampaignReady);
            broker.Subscribe<NetworkAwaySummary>(HandleSummary);
            AwaySummary.SendShown = () => network.SendAll(new NetworkAwaySummaryShown { ProtocolVersion = ProtocolVersion });
            Current = this;
        }

        public void Dispose()
        {
            if (!active) return;
            broker.Unsubscribe<CampaignReady>(HandleCampaignReady);
            broker.Unsubscribe<NetworkAwaySummary>(HandleSummary);
            AwaySummary.SendShown = null;
            if (ReferenceEquals(Current, this)) Current = null;
        }

        private void HandleCampaignReady(MessagePayload<CampaignReady> payload) =>
            network.SendAll(new NetworkRequestAwaySummary { ProtocolVersion = ProtocolVersion });

        private void HandleSummary(MessagePayload<NetworkAwaySummary> payload)
        {
            var msg = payload.What;
            // No lines is a summary too: away for a while, and nothing affected them.
            var lines = msg.Lines ?? new List<string>();
            Log.Info($"away summary: received {lines.Count} line(s)");
            AwaySummary.Received(msg.Days, lines);
        }
    }
}

namespace Coop.Core.Server.Services.ModderLordsCompat.Handlers
{
    /// <summary>Server: answers a returning player's request with what happened while they were away (<see cref="AwaySummary"/>).</summary>
    public sealed class AwaySummaryServerHandler : IHandler
    {
        private readonly IMessageBroker broker;
        private readonly INetwork network;
        private readonly bool active;

        /// <summary>Kept alive here: Coop's broker holds subscribers weakly (see the client handler).</summary>
        public static AwaySummaryServerHandler? Current { get; private set; }

        public AwaySummaryServerHandler(IMessageBroker broker, INetwork network)
        {
            this.broker = broker;
            this.network = network;
            if (!CoopProbe.Present) return;
            active = true;
            broker.Subscribe<NetworkRequestAwaySummary>(HandleRequest);
            broker.Subscribe<NetworkAwaySummaryShown>(HandleShown);
            Current = this;
        }

        public void Dispose()
        {
            if (!active) return;
            broker.Unsubscribe<NetworkRequestAwaySummary>(HandleRequest);
            broker.Unsubscribe<NetworkAwaySummaryShown>(HandleShown);
            if (ReferenceEquals(Current, this)) Current = null;
        }

        private static string? ControllerOf(object? who) =>
            who is NetPeer peer && ContainerProvider.TryResolve<IPlayerManager>(out var players) && players.TryGetPlayer(peer, out var player) && player is not null
                ? player.ControllerId : null;

        private void HandleRequest(MessagePayload<NetworkRequestAwaySummary> payload)
        {
            if (payload.Who is not NetPeer peer) return;
            // Asked once per join, from the map, whether or not the player was ever away: the moment for the join notice.
            AnnounceServerHandler.Current?.Welcome(peer);
            if (ControllerOf(peer) is not { } id) return;
            GameThread.RunSafe(() =>
            {
                if (AwaySummary.For(id) is not { } summary) return;
                Log.Info($"away summary: sending {summary.Lines.Count} line(s) to {id}");
                network.Send(peer, new NetworkAwaySummary { Days = summary.Days, Lines = summary.Lines, ProtocolVersion = global::Coop.Core.Client.Services.ModderLordsCompat.Handlers.AwaySummaryClientHandler.ProtocolVersion });
            }, false, "ModderLords away summary");
        }

        private void HandleShown(MessagePayload<NetworkAwaySummaryShown> payload)
        {
            if (ControllerOf(payload.Who) is not { } id) return;
            GameThread.RunSafe(() => AwaySummary.Shown(id), false, "ModderLords away summary shown");
        }
    }
}
