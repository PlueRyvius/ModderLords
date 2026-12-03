"""Where the bot's messages go. Pick one with NOTIFIER; add another by writing a class with send(text) and
registering it in NOTIFIERS."""

import sys

from .http import request

DISCORD_LIMIT = 1900


class LogNotifier:
    """Writes messages to the container's log (docker compose logs)."""

    def send(self, text):
        print(f"[message]\n{text}", file=sys.stderr, flush=True)


class DiscordNotifier:
    """Posts to a Discord channel webhook. Mentions are switched off, so no text from a report can ping anyone."""

    def __init__(self, webhook_url):
        self.url = webhook_url

    def send(self, text):
        for chunk in split(text, DISCORD_LIMIT):
            request("POST", self.url, body={"content": chunk, "allowed_mentions": {"parse": []}})


NOTIFIERS = {
    "discord": lambda cfg: DiscordNotifier(cfg.discord_webhook_url) if cfg.discord_webhook_url else None,
    "log": lambda cfg: LogNotifier(),
}


def make(cfg):
    """The configured notifier, or the log when it is not set up (or this is a dry run)."""
    if cfg.dry_run:
        return LogNotifier()
    factory = NOTIFIERS.get(cfg.notifier)
    if factory is None:
        raise ValueError(f"Unknown NOTIFIER {cfg.notifier!r}; one of {', '.join(NOTIFIERS)}.")
    return factory(cfg) or LogNotifier()


def split(text, limit):
    """Pieces of at most `limit` characters, broken at line ends where possible."""
    out, cur = [], ""
    for line in text.splitlines(keepends=True):
        while len(line) > limit:
            if cur:
                out.append(cur)
                cur = ""
            out.append(line[:limit])
            line = line[limit:]
        if len(cur) + len(line) > limit:
            out.append(cur)
            cur = ""
        cur += line
    if cur:
        out.append(cur)
    return out
