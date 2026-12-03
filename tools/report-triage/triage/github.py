"""The few GitHub calls the bot makes. The token needs Issues: read and write on the one repository, nothing else."""

import urllib.parse

from .http import HttpError, request

API = "https://api.github.com"


class GitHub:
    def __init__(self, token, repo):
        self.repo = repo
        self.headers = {
            "Authorization": f"Bearer {token}",
            "Accept": "application/vnd.github+json",
            "X-GitHub-Api-Version": "2022-11-28",
        }

    def _call(self, method, path, body=None):
        return request(method, f"{API}{path}", headers=self.headers, body=body)

    def ensure_label(self, name, color="b60205", description="Automatic crash reports, grouped by error signature"):
        try:
            self._call("GET", f"/repos/{self.repo}/labels/{urllib.parse.quote(name)}")
        except HttpError as e:
            if e.status != 404:
                raise
            self._call("POST", f"/repos/{self.repo}/labels", {"name": name, "color": color, "description": description})

    def find_by_marker(self, marker, label):
        """The issue whose body holds `marker`, if the search index has it: how the bot finds its issues again if its
        database is lost."""
        # Search by the bare hash, which the body also shows in its links: an HTML comment may not be indexed.
        q = f'repo:{self.repo} is:issue label:"{label}" {marker.split(":")[-1]} in:body'
        found = self._call("GET", f"/search/issues?q={urllib.parse.quote(q)}&per_page=5")
        for item in (found or {}).get("items", []):
            if marker in (item.get("body") or ""):
                return item
        return None

    def get(self, number):
        return self._call("GET", f"/repos/{self.repo}/issues/{number}")

    def create(self, title, body, labels):
        return self._call("POST", f"/repos/{self.repo}/issues", {"title": title, "body": body, "labels": labels})

    def update(self, number, title, body):
        return self._call("PATCH", f"/repos/{self.repo}/issues/{number}", {"title": title, "body": body})

    def comment(self, number, body):
        return self._call("POST", f"/repos/{self.repo}/issues/{number}/comments", {"body": body})
