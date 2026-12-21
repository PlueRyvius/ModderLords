namespace ModderLords.Foundry;

public sealed record Area(string Id, string Name, string Ask);

/// <summary>
/// What goes wrong in Coop without a player clicking anything, collected from our own compat work and from what Coodsz
/// had to solve. Every assessment answers each one, even if only to say it doesn't apply.
/// </summary>
public static class Areas
{
    public static readonly IReadOnlyList<Area> All =
    [
        new("server", "A dedicated server",
            "A separate program with no graphics. Does it ship server files, or only client ones? Does it wait for a screen, menu, map view or pop-up answer that a server never has (an automatic \"yes\" can accept a war)? Does it use view, sound, face or Windows desktop code, or items, races, skeletons and animations whose assets only the client has? How does it tell that it is on a server? Which of its submodules and libraries must not load there?"),
        new("hosted", "Hosting from the game's menu",
            "The server is then a second copy of the normal game, with no player at it. Does a check for a dedicated server say no there, so that client code, windows and tracing run? What opens or waits there with nobody to answer?"),
        new("world", "World creation and the map",
            "What does it set up only when a campaign is created, so that a world made without it lacks it for good? Does it change the campaign map, borders, settlements, kingdoms, terrain or the distance cache? If so, what does a dedicated server's own map code read instead of it? Does it use pathfinding or battle scene lookup, where a bad answer can crash the server? Must the save match the map's version?"),
        new("startup", "Start-up and load order",
            "Must it load before or after Coop? Does it act before the campaign has loaded or the player has joined, when the side and the main hero aren't known yet? Does it rely on the main menu step, which a server may never reach? How does it detect Coop, and does that still work?"),
        new("simulation", "The world's daily life",
            "For each timed event and AI decision: which side runs it, does the result reach the other side, and does a player's clan get treated as an AI clan? Is anything done once per PC instead of once?"),
        new("events", "Events that don't arrive",
            "Which game events does it wait for? Coop replaces some game methods and runs others on one side only, so an event such as a battle ending, a recruitment or an inventory exchange may never fire where the mod listens."),
        new("rules", "Game rules worked out on each PC",
            "Do its rule changes give the same answer on every PC, for every player, without data only one side has? Do they change anything while only being asked for a number? Do they build on the previous mod's rule, or start again from the game's own?"),
        new("battles", "Battles",
            "Battles run on players' PCs, and one PC controls each soldier. What does it do to soldiers another PC controls, and would it happen twice? How do kills, rewards and results reach the server? Does it spawn, remove or re-equip anyone, or choose the scene?"),
        new("clashes", "Clashes with Coop's own changes",
            "For each game method both change: which runs first, can either stop the other, and does the mod's later code still run after Coop skipped the original? Does it change a method that Coop replaces completely?"),
        new("sending", "Things Coop can't send",
            "Does it add its own kinds of party, kingdom vote, barter, quest, location or game object? Does it create heroes, clans, kingdoms, parties or troops on a player's PC, where Coop knows nothing of them? Does it rely on ids being the same on every PC?"),
        new("joining", "Joining, leaving and being away",
            "What happens to what it gives or records when a character is created, since Coop swaps that hero for the server's copy? Who sets the starting position, gold and gear? Does it assume the player has met someone, or that every hero has a template? What does a late joiner miss: list every piece of set-up the mod does once when a campaign starts or loads (new game, game start, session launch, a loop over all clans or heroes), and say whether it also happens for a player whose character is made later. What does the player's game send or say to the server (a hello, a report, a request for state), and is it sent again for the server's campaign after character creation and after a rejoin, or only once per game session? Does a joining player get the mod's own state at once, or only at the server's next push? What happens to an absent player's parties, votes, prompts and timers?"),
        new("saves", "Saves, reloads and removal",
            "What does it keep in the save or in its own files, and who writes it? Does it survive a server restart and an autosave with no screen? What happens to a single player save brought into Coop, and to the world if the mod is removed?"),
        new("threads", "Threads",
            "Does it keep caches that rule changes or name lookups fill as needed? Coop moves parties on several threads at once, and a half-built cache makes it skip that party. Does it touch the game from its own threads?"),
        new("speed", "Speed and network load",
            "What runs every frame or for every party or soldier, and does it log, search or read files there? How big is the data players would need, and how often does it change? Can one failing daily handler repeat forever?"),
        new("chance", "Chance, time and language",
            "Is each random roll made once, on one side? Does any order or tie depend on the PC, its language or its clock? Does it pause or change game speed?"),
        new("needs", "Other mods, DLC and versions",
            "What must be installed with it, on players' PCs and on the server, and which library versions does it bring? Does it behave differently with War Sails? Is there already a Coop patch for it, and would both run? Do settings have to match?"),
    ];
}
