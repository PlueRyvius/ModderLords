"""Settings, all from the environment (the compose file reads them from .env)."""

import os
from dataclasses import dataclass

PLACEHOLDER = "REPLACE_ME"


def _env(name, default=""):
    value = (os.environ.get(name) or default).strip()
    # The shipped .env has REPLACE_ME... where Andy pastes a secret; until then the setting counts as unset.
    return "" if value.startswith(PLACEHOLDER) else value


def _int(name, default):
    return int(_env(name, str(default)) or default)


def _float(name, default):
    return float(_env(name, str(default)) or default)


@dataclass
class Config:
    export_url: str = "https://modderlords-report-dashboard.modderlords.workers.dev/export"
    export_token: str = ""
    dashboard_url: str = "https://modderlords-report-dashboard.modderlords.workers.dev"
    github_token: str = ""
    github_repo: str = "PlueRyvius/ModderLords"
    issue_label: str = "crash-report"
    issue_kinds: tuple = ("crash", "failed-start", "desync", "game-crash")
    issue_min_reports: int = 2
    notifier: str = "discord"
    discord_webhook_url: str = ""
    db_path: str = "/data/triage.db"
    run_at: str = "03:30"
    dry_run: bool = False
    digest: str = "notable"
    regression_min_sessions: int = 20
    regression_min_crashes: int = 3
    regression_factor: float = 2.0
    regression_min_delta: float = 0.05

    @classmethod
    def from_env(cls):
        d = cls()
        return cls(
            export_url=_env("EXPORT_URL", d.export_url),
            export_token=_env("EXPORT_TOKEN"),
            dashboard_url=_env("DASHBOARD_URL", d.dashboard_url).rstrip("/"),
            github_token=_env("GITHUB_TOKEN"),
            github_repo=_env("GITHUB_REPO", d.github_repo),
            issue_label=_env("ISSUE_LABEL", d.issue_label),
            issue_kinds=tuple(k.strip() for k in _env("ISSUE_KINDS", ",".join(d.issue_kinds)).split(",") if k.strip()),
            issue_min_reports=_int("ISSUE_MIN_REPORTS", d.issue_min_reports),
            notifier=_env("NOTIFIER", d.notifier).lower(),
            discord_webhook_url=_env("DISCORD_WEBHOOK_URL"),
            db_path=_env("DB_PATH", d.db_path),
            run_at=_env("RUN_AT", d.run_at),
            dry_run=_env("DRY_RUN", "0").lower() in ("1", "true", "yes"),
            digest=_env("DIGEST", d.digest).lower(),
            regression_min_sessions=_int("REGRESSION_MIN_SESSIONS", d.regression_min_sessions),
            regression_min_crashes=_int("REGRESSION_MIN_CRASHES", d.regression_min_crashes),
            regression_factor=_float("REGRESSION_FACTOR", d.regression_factor),
            regression_min_delta=_float("REGRESSION_MIN_DELTA", d.regression_min_delta),
        )

    def missing(self):
        """What is not set yet, by the name in .env."""
        out = []
        if not self.export_token:
            out.append("EXPORT_TOKEN")
        if not self.github_token:
            out.append("GITHUB_TOKEN")
        if self.notifier == "discord" and not self.discord_webhook_url:
            out.append("DISCORD_WEBHOOK_URL")
        return out
