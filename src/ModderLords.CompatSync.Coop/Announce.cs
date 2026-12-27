using System;
using System.Collections.Generic;
using System.IO;
using Common;
using Common.Messaging;
using Common.Network;
using LiteNetLib;
using ModderLords.CompatSync;
using ModderLords.CompatSync.Coop;
using ModderLords.CompatSync.Coop.Admin;
using ModderLords.CompatSync.Messages;
using TaleWorlds.Library;

namespace ModderLords.CompatSync.Coop.Admin
{
    internal static class AnnounceAdmin
    {
        /// <summary><c>modderlords.announce &lt;req&gt; &lt;hex&gt;</c> (<see cref="AnnounceWire"/>): shows the text on every connected player's screen.</summary>
        [CommandLineFunctionality.CommandLineArgumentFunction("announce", AdminWire.CommandGroup)]
        public static string AnnounceCommand(List<string> args) => PlayerAdmin.Run("announce", args, req =>
        {
            if (args.Count < 2 || !AnnounceWire.TryDecode(args[1], out var text))
                return AdminWire.Reply("announce", req, "Usage: modderlords.announce <request id> <hex of the text>");
            if (global::Coop.Core.Server.Services.ModderLordsCompat.Handlers.AnnounceServerHandler.Current is not { } handler)
                return AdminWire.Reply("announce", req, "No Coop server session is running.");
            handler.Send(text);
            Log.Info("announcement sent to players: " + text);
            return AdminWire.Reply("announce", req, null);
        });
    }
}

// Coop discovers handlers by namespace prefix; see ServerSettingsHandler.
namespace Coop.Core.Server.Services.ModderLordsCompat.Handlers
{
    /// <summary>Server: sends host announcements to every client.</summary>
    public sealed class AnnounceServerHandler : IHandler
    {
        public const int ProtocolVersion = 1;
        private readonly INetwork network;

        public static AnnounceServerHandler? Current { get; private set; }

        public AnnounceServerHandler(INetwork network)
        {
            this.network = network;
            if (!CoopProbe.Present) return;
            Current = this;
        }

        public void Send(string text) => network.SendAll(new NetworkAnnouncement { Text = text, ProtocolVersion = ProtocolVersion });

        /// <summary>
        /// The file whose text each player is shown when they reach the map: set by the server's unit on a Linux machine,
        /// and there only on a Live Server (docs/LIVE-SERVERS.md). Read at each join, so changing it needs no restart.
        /// </summary>
        public const string JoinNoticeFileVariable = "MODDERLORDS_JOIN_NOTICE_FILE";

        private const int JoinNoticeMaxLength = 500;

        /// <summary>Shows one player the join notice, when the server has one. Called once their game is on the map.</summary>
        public void Welcome(NetPeer peer)
        {
            try
            {
                if (Environment.GetEnvironmentVariable(JoinNoticeFileVariable) is not { Length: > 0 } file || !File.Exists(file)) return;
                var text = File.ReadAllText(file).Trim();
                if (text.Length == 0) return;
                if (text.Length > JoinNoticeMaxLength) text = text.Substring(0, JoinNoticeMaxLength);
                network.Send(peer, new NetworkAnnouncement { Text = text, ProtocolVersion = ProtocolVersion });
                Log.Info("join notice sent to a player");
            }
            catch (Exception ex) { Log.Warn("join notice not sent: " + ex.Message); }
        }

        public void Dispose()
        {
            if (ReferenceEquals(Current, this)) Current = null;
        }
    }
}

namespace Coop.Core.Client.Services.ModderLordsCompat.Handlers
{
    /// <summary>Client: shows host announcements on screen.</summary>
    public sealed class AnnounceClientHandler : IHandler
    {
        /// <summary>
        /// Coop's broker holds subscribers by a weak reference to their target and drops one whose target is gone; a
        /// static method has none, so it was dropped at the first message. The live handler is kept here.
        /// </summary>
        public static AnnounceClientHandler? Current { get; private set; }

        private readonly IMessageBroker broker;
        private readonly bool active;

        public AnnounceClientHandler(IMessageBroker broker)
        {
            this.broker = broker;
            if (!CoopProbe.Present) return;
            active = true;
            broker.Subscribe<NetworkAnnouncement>(Handle);
            Current = this;
        }

        public void Dispose()
        {
            if (active) broker.Unsubscribe<NetworkAnnouncement>(Handle);
            if (ReferenceEquals(Current, this)) Current = null;
        }

        private void Handle(MessagePayload<NetworkAnnouncement> payload)
        {
            var text = payload.What.Text;
            Log.Info("announcement from the server: " + text);
            GameThread.RunSafe(() => InformationManager.DisplayMessage(new InformationMessage("[Server] " + text, Colors.Yellow)),
                false, "ModderLords announcement");
        }
    }
}
