"""Python 3.10+ client for the opt-in CageUGC loopback API. No dependencies."""
import json
import os
import uuid
from urllib.error import HTTPError
from urllib.request import HTTPRedirectHandler, ProxyHandler, Request, build_opener


class LocalOnly(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


class Cage:
    def __init__(self, token=None, port=None):
        self.key = token or os.environ["CAGE_API_TOKEN"]
        port = int(port or os.getenv("CAGE_API_PORT", "46281"))
        if not 1024 <= port <= 65535:
            raise ValueError("Invalid port")
        self.url = f"http://127.0.0.1:{port}/v1/"
        self.http = build_opener(ProxyHandler({}), LocalOnly())

    def _request(self, path, payload=None, request_id=None, timeout=145):
        headers = {"Authorization": "Bearer " + self.key}
        data = None
        if payload is not None:
            data = json.dumps(payload, ensure_ascii=False).encode("utf-8")
            headers["Content-Type"] = "application/json"
            headers["X-Cage-Request-Id"] = str(request_id or uuid.uuid4())
        req = Request(self.url + path, data, headers)
        try:
            with self.http.open(req, timeout=timeout) as response:
                return json.load(response)
        except HTTPError as exc:
            try:
                detail = json.loads(exc.read())
            except ValueError:
                detail = {"status": exc.code}
            raise RuntimeError(detail.get("error", detail.get("data", detail))) from None

    def info(self):
        return self._request("info")

    def tools(self):
        return self._request("tools")["tools"]

    def call(self, name, arguments=None, request_id=None, timeout=145):
        if not name.startswith("cage_") or not name.replace("_", "").isalnum():
            raise ValueError("Expected a cage_* tool name")
        return self._request("tools/" + name, arguments or {}, request_id, timeout)

    def invoke(self, provider, tool, arguments):
        return self.call("cage_extension", {"action": "call", "provider": provider,
                                            "tool": tool, "input": arguments})


if __name__ == "__main__":
    cage = Cage()
    print(cage.info())
    print([tool["name"] for tool in cage.tools()])
