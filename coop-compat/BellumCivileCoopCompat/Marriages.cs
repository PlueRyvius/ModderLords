using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BarterSystem.Barterables;
using TaleWorlds.CampaignSystem.Party;

namespace BellumCivileCoopCompat
{
    // A marriage proposed in conversation in co-op (docs/BELLUM-COOP-COVERAGE.md, stage 4d): a player picks a member of
    // their house and one of a lord's, and the house the couple will belong to, then bargains over the marriage
    // (SpecificMarriageProposalBehavior).
    //
    // The conversation and the barter run on the player's PC. Bellum ties its terms (the couple, the chosen house and its
    // price) to the barter's MarriageBarterable there. Coop sends an accepted marriage barter to its server, which builds a
    // new MarriageBarterable for the same couple and applies it as that player. That new one had no terms, so Bellum gave
    // it its default ones: the house the couple joined was not the one agreed, and the price was not the one the PC
    // bargained over. So when the barter opens, the PC sends the terms to the server. When Coop's server builds its
    // MarriageBarterable for that player and couple, the terms are bound to it. Bellum then prices and checks it as on
    // the PC, and the wedding puts the couple in the agreed house.
    //
    // Bellum 1.5.9 agrees a dowry in the conversation and replaces the barter on the PC with its own items for it. Coop sends
    // those as plain gold and goods, so on the server the marriage must be worth to the other house just what was agreed:
    // the dowry it asks when the couple joins the player's house, or the most it offers when they join its own. The PC
    // sends the sum. The server works out Bellum's own sum too, and uses that instead when the PC's is off by more than a
    // quarter in the player's favor (relations and purses may differ a little between them).
    // Two things it added stay out of players' reach here:
    // - A betrothal of a child would be pledged on that PC alone, so the lord asks to wait until both are of age.
    // - A lord's retainer may now wed into the player's family. Bellum tells its rank rules so only in the conversation, so
    //   the server is told of the couple with the terms.
    //
    // A companion may marry as a member of a house only where Bellum keeps households (HouseholdMembership.Supports): a
    // lords' house, or the player's own. On the server "the player's own" is Coop's placeholder, so a player's companion was
    // no one's to marry there, and Coop refused the barter ("no longer eligible"). On the server every player's house
    // counts as the player's own for this.
    public static class Marriages
    {
        private const string BehaviourType = "BellumCivile.Behaviors.SpecificMarriageProposalBehavior";
        private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
        private static readonly Dictionary<Hero, Terms> Pending = new Dictionary<Hero, Terms>();
        private static int _sent, _bound, _houses;
        [ThreadStatic] private static bool _binding;

        private sealed class Terms
        {
            public Hero Player, Other;
            public Clan Destination;
            public int Dowry = -1;
            public DateTime Until;
        }

        private sealed class Price
        {
            public Clan Player, Other, Destination;
            public int Dowry;
        }

        /// <summary>Server, Bellum 1.5.9 and later: what a player's marriage barter is worth to the other house.</summary>
        private static readonly ConditionalWeakTable<MarriageBarterable, Price> Prices = new ConditionalWeakTable<MarriageBarterable, Price>();

        /// <summary>Server: couples of unequal rank a player agreed with a lord, until when.</summary>
        private static readonly Dictionary<(Hero, Hero), DateTime> Elevated = new Dictionary<(Hero, Hero), DateTime>();

        public static string Summary() => (_bound > 0 ? "; marriage terms kept for players " + _bound : _sent > 0 ? "; marriage terms sent " + _sent : "")
            + (_houses > 0 ? "; players' households counted " + _houses : "");

        public static void Install(Harmony harmony)
        {
            var behaviour = AccessTools.TypeByName(BehaviourType);
            var open = behaviour == null ? null : AccessTools.Method(behaviour, "OpenBarter");
            var ctor = AccessTools.Constructor(typeof(MarriageBarterable), new[] { typeof(Hero), typeof(PartyBase), typeof(Hero), typeof(Hero) });
            if (open == null || ctor == null || Bellum.Create == null || (Bellum.Bind == null && (Bellum.BindAgreement == null || Bellum.Quoted == null || !Bellum.CanQuote)))
            {
                SubModule.Log("Marriages: Bellum's marriage proposal not found; its lines stay off on players' PCs.");
                return;
            }
            harmony.Patch(open, prefix: new HarmonyMethod(typeof(Marriages), nameof(OpenPrefix)));
            harmony.Patch(ctor, postfix: new HarmonyMethod(typeof(Marriages), nameof(BuiltPostfix)));
            var supports = AccessTools.TypeByName("BellumCivile.HouseholdMembership") is Type membership ? AccessTools.Method(membership, "Supports", new[] { typeof(Clan) }) : null;
            if (supports != null)
                harmony.Patch(supports, postfix: new HarmonyMethod(typeof(Marriages), nameof(SupportsPostfix)));
            else
                SubModule.Log("Marriages: Bellum's HouseholdMembership.Supports not found; a player's companion may not marry on the server.");
            var value = AccessTools.Method(typeof(MarriageBarterable), "GetUnitValueForFaction");
            if (value != null)
                harmony.Patch(value, postfix: new HarmonyMethod(typeof(Marriages), nameof(ValuePostfix)) { priority = Priority.Last });
            Agency.Handle("marriage", OnTerms);
            var later = new List<string>();
            if (Bellum.Bind == null)
            {
                var standing = AccessTools.TypeByName("BellumCivile.MarriageParticipantPolicy") is Type policy ? AccessTools.DeclaredMethod(policy, "SameMarriageStanding") : null;
                if (standing == null) later.Add("SameMarriageStanding");
                else harmony.Patch(standing, postfix: new HarmonyMethod(typeof(Marriages), nameof(StandingPostfix)));
            }
            var pledge = AccessTools.DeclaredMethod(behaviour, "StartBetrothalBarter");
            if (pledge != null)
            {
                _needsBetrothal = AccessTools.DeclaredMethod(behaviour, "NeedsBetrothal", new[] { typeof(Hero), typeof(Hero) });
                var wait = AccessTools.DeclaredPropertyGetter(behaviour, "RetainersMustWait");
                if (wait == null || _needsBetrothal == null) later.Add("RetainersMustWait");
                else harmony.Patch(wait, postfix: new HarmonyMethod(typeof(Marriages), nameof(MustWaitPostfix)));
                harmony.Patch(pledge, prefix: new HarmonyMethod(typeof(Marriages), nameof(PledgePrefix)));
            }
            if (later.Count > 0)
                SubModule.Log("Marriages: not found in this Bellum version: " + string.Join(", ", later));
            SubModule.Log("Marriages: a player's marriage terms are kept when the server concludes the marriage.");
        }

        // Both sides: what the marriage is worth to the other house, in the log once per barter (the PC and the server
        // must agree on it).
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MarriageBarterable, object> Logged = new System.Runtime.CompilerServices.ConditionalWeakTable<MarriageBarterable, object>();

        private static void ValuePostfix(MarriageBarterable __instance, IFaction faction, ref int __result)
        {
            if (__instance != null && faction != null && Coop.OnServer && Prices.TryGetValue(__instance, out var price)
                && (faction == price.Other || (faction == price.Other.Kingdom && faction != price.Player.Kingdom)))
                __result = price.Destination == price.Other ? price.Dowry : -price.Dowry;
            if (__instance == null || Logged.TryGetValue(__instance, out _) || !(Coop.OnServer || Coop.OnPlayerPc))
                return;
            if (__instance.ProposingHero?.Clan == null || (faction != __instance.ProposingHero.Clan && faction != __instance.HeroBeingProposedTo?.Clan))
                return;
            if (Coop.OnServer && !Coop.IsPlayerHero(__instance.OriginalOwner) && !Bellum.Reading())
                return;
            Logged.Add(__instance, null);
            SubModule.Log("Marriages: " + __instance.HeroBeingProposedTo?.StringId + " and " + __instance.ProposingHero.StringId + (Bellum.Reading() ? " natively" : "") + " are worth " + __result + " to " + faction.StringId
                + " (as " + Hero.MainHero?.StringId + ", in " + Clan.PlayerClan?.StringId + ").");
        }

        // Server: a player's house keeps a household, as the player's own does in single player.
        private static void SupportsPostfix(Clan clan, ref bool __result)
        {
            if (__result || clan == null || !Coop.OnServer || clan.IsEliminated || clan.IsBanditFaction || clan.Leader == null || !clan.Leader.IsAlive || !Coop.IsPlayerClan(clan))
                return;
            __result = true;
            _houses++;
        }

        // Server: a couple a player agreed with a lord may wed although one is a retainer, as Bellum allows in its conversation.
        private static void StandingPostfix(Hero __0, Hero __1, ref bool __result)
        {
            if (__result || !Coop.OnServer || __0 == null || __1 == null || Elevated.Count == 0) return;
            __result = (Elevated.TryGetValue((__0, __1), out var until) || Elevated.TryGetValue((__1, __0), out until)) && until > DateTime.UtcNow;
        }

        private static MethodInfo _needsBetrothal;

        // Player's PC: a child's betrothal waits. Bellum's own line for it: "speak of it again when both are of age".
        private static void MustWaitPostfix(object __instance, ref bool __result)
        {
            if (__result || !Coop.OnPlayerPc) return;
            __result = _needsBetrothal.Invoke(null, new[] { Field(__instance, "_selectedPlayerHero"), Field(__instance, "_selectedOtherHero") }) is true;
        }

        private static bool PledgePrefix(object __instance)
        {
            if (!Coop.OnPlayerPc) return true;
            var outcome = AccessTools.Field(__instance.GetType(), "_pledgeOutcome");
            if (outcome != null) outcome.SetValue(__instance, Enum.Parse(outcome.FieldType, "Cancelled"));
            SubModule.Tell(PlayerActions.Line);
            return false;
        }

        // Player's PC: the barter opens; the terms go to the server first.
        private static void OpenPrefix(object agreement)
        {
            if (!Coop.OnPlayerPc || agreement == null)
                return;
            var player = Field(agreement, "Player") as Hero;
            var other = Field(agreement, "Other") as Hero;
            var destination = Field(agreement, "Destination") as Clan;
            if (player == null || other == null || destination == null)
                return;
            var dowry = AccessTools.Property(agreement.GetType(), "NegotiatedDowryQuote")?.GetValue(agreement, null) as int? ?? -1;
            if (Agency.ToServer("marriage", player.StringId, other.StringId, destination.StringId, dowry.ToString(CultureInfo.InvariantCulture)))
            {
                _sent++;
                SubModule.Log("Marriages: " + player.StringId + " and " + other.StringId + " in " + destination.StringId + " sent to the server.");
            }
        }

        // Server: a player's terms, kept until Coop builds that player's marriage barter.
        private static void OnTerms(Hero sender, string[] args)
        {
            if (args.Length < 3 || sender == null)
                return;
            var player = Hero.FindFirst(h => h.StringId == args[0]);
            var other = Hero.FindFirst(h => h.StringId == args[1]);
            var destination = Clan.FindFirst(c => c.StringId == args[2]);
            string outcome;
            if (player == null || other == null || destination == null)
                outcome = "refused: no such hero or house";
            else if (player.Clan == null || player.Clan != sender.Clan)
                outcome = "refused: " + player.StringId + " is not of the player's house";
            else if (destination != player.Clan && destination != other.Clan)
                outcome = "refused: " + destination.StringId + " is neither of their houses";
            else
            {
                var dowry = args.Length > 3 && int.TryParse(args[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sum) ? sum : -1;
                Pending[sender] = new Terms { Player = player, Other = other, Destination = destination, Dowry = dowry, Until = DateTime.UtcNow + Lifetime };
                foreach (var old in Elevated.Where(e => e.Value <= DateTime.UtcNow).Select(e => e.Key).ToList()) Elevated.Remove(old);
                if (Bellum.Raises(player, other, destination)) Elevated[(player, other)] = DateTime.UtcNow + Lifetime;
                outcome = "kept";
            }
            SubModule.Log("Marriages: " + sender.StringId + "'s terms for " + args[0] + " and " + args[1] + " in " + args[2] + ": " + outcome + ".");
        }

        // Server: Coop builds the player's marriage barter; the player's terms are bound to it before Bellum reads it.
        private static void BuiltPostfix(MarriageBarterable __instance, Hero owner, Hero heroBeingProposedTo, Hero proposingHero)
        {
            if (_binding || owner == null || !Coop.OnServer || !Pending.TryGetValue(owner, out var terms))
                return;
            if (terms.Until < DateTime.UtcNow)
            {
                Pending.Remove(owner);
                return;
            }
            var pair = (terms.Player == heroBeingProposedTo && terms.Other == proposingHero) || (terms.Player == proposingHero && terms.Other == heroBeingProposedTo);
            if (!pair || Bellum.Reading())
                return;
            Pending.Remove(owner);
            _binding = true;
            try
            {
                var agreement = Bellum.Create.Invoke(null, new object[] { terms.Player, terms.Other, terms.Destination, true });
                var bound = false;
                if (Bellum.Bind != null)
                    bound = Bellum.Bind.Invoke(null, new object[] { __instance, agreement, null }) is true;
                else
                {
                    if (Bellum.Raises(terms.Player, terms.Other, terms.Destination)) Bellum.Raised?.SetValue(agreement, true, null);
                    var own = Bellum.Quote(agreement, terms.Player, terms.Other, terms.Destination);
                    var fair = terms.Destination == terms.Player.Clan ? terms.Dowry >= own * .75 : terms.Dowry >= 0 && terms.Dowry <= own * 1.25;
                    var dowry = fair ? terms.Dowry : own;
                    Bellum.Quoted.SetValue(agreement, (int?)dowry, null);
                    Bellum.BindAgreement.Invoke(null, new object[] { __instance, agreement });
                    Prices.Remove(__instance);
                    Prices.Add(__instance, new Price { Player = terms.Player.Clan, Other = terms.Other.Clan, Destination = terms.Destination, Dowry = dowry });
                    SubModule.Log("Marriages: the dowry agreed is " + dowry + " (the player's PC said " + terms.Dowry + ", Bellum here " + own + ").");
                    bound = true;
                }
                if (bound) _bound++;
                SubModule.Log("Marriages: " + owner.StringId + "'s marriage of " + terms.Player.StringId + " and " + terms.Other.StringId + " concluded in "
                    + terms.Destination.StringId + (bound ? "." : ": Bellum did not take the terms."));
            }
            catch (Exception ex)
            {
                SubModule.Log("Marriages: binding " + owner.StringId + "'s terms threw: " + ex.GetBaseException().Message);
            }
            finally { _binding = false; }
        }

        private static object Field(object o, string name) => o == null ? null : AccessTools.Field(o.GetType(), name)?.GetValue(o);

        // Bellum's members, looked up once.
        private static class Bellum
        {
            private static readonly Type Agreement = AccessTools.TypeByName("BellumCivile.PlayerMarriageAgreement");
            private static readonly Type Pricing = AccessTools.TypeByName("BellumCivile.PlayerMarriagePricing");
            private static readonly System.Reflection.FieldInfo ReadingNative = Pricing == null ? null : AccessTools.Field(Pricing, "ReadingNative");
            public static readonly System.Reflection.MethodInfo Create = Agreement == null ? null : AccessTools.Method(Agreement, "Create");
            public static readonly System.Reflection.MethodInfo Bind = Pricing == null ? null : AccessTools.Method(Pricing, "Bind");

            // Bellum 1.5.9: the terms are bound without a price, and the price comes from the conversation's negotiation.
            public static readonly MethodInfo BindAgreement = Pricing == null || Agreement == null ? null : AccessTools.Method(Pricing, "BindAgreement", new[] { typeof(MarriageBarterable), Agreement });
            public static readonly PropertyInfo Quoted = Agreement == null ? null : AccessTools.Property(Agreement, "NegotiatedDowryQuote");
            public static readonly PropertyInfo Raised = Agreement == null ? null : AccessTools.Property(Agreement, "RetainerElevationNegotiated");
            private static readonly MethodInfo Base = Pricing == null ? null : AccessTools.Method(Pricing, "NegotiatedQuote");
            private static readonly MethodInfo Score = AccessTools.TypeByName("BellumCivile.Behaviors.BellumMarriageStrategyHelper") is Type helper ? AccessTools.Method(helper, "DirectProposalScore") : null;
            private static readonly MethodInfo Adjust = AccessTools.TypeByName("BellumCivile.Behaviors.DirectMarriageNegotiation") is Type negotiation ? AccessTools.Method(negotiation, "AdjustDowry") : null;
            private static readonly MethodInfo Threshold = AccessTools.TypeByName("BellumCivile.BellumCivileOptions") is Type options ? AccessTools.PropertyGetter(options, "MarriageAcceptanceThreshold") : null;
            private static readonly MethodInfo Family = AccessTools.TypeByName("BellumCivile.HouseholdMembership") is Type membership ? AccessTools.Method(membership, "IsFamily") : null;
            private static readonly MethodInfo Retainer = Family == null ? null : AccessTools.Method(Family.DeclaringType, "IsRetainer");

            public static bool CanQuote => Base != null && Score != null && Adjust != null && Threshold != null;

            /// <summary>The dowry as Bellum's conversation works it out (SpecificMarriageProposalBehavior.SelectHousehold).</summary>
            public static int Quote(object agreement, Hero player, Hero other, Clan destination)
            {
                var joins = destination == player.Clan;
                var score = Score.Invoke(null, new object[] { other, player, destination, false });
                var sum = (int)Adjust.Invoke(null, new[] { Base.Invoke(null, new[] { agreement }), score, Threshold.Invoke(null, null), joins });
                return joins ? sum : Math.Min(sum, destination.Leader?.Gold ?? 0);
            }

            /// <summary>Whether this is a lord's retainer wed into the player's family, which joins the player's house.</summary>
            public static bool Raises(Hero player, Hero other, Clan destination) => Raised != null && Family != null && Retainer != null
                && destination == player.Clan && Family.Invoke(null, new object[] { player }) is true && Retainer.Invoke(null, new object[] { other }) is true;

            // Bellum builds a MarriageBarterable of its own while pricing one (to read the game's own value); that one
            // stays as it is.
            public static bool Reading() => ReadingNative?.GetValue(null) is true;
        }
    }
}
