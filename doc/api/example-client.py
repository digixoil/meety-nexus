#!/usr/bin/env python3
"""A small client for Meety Nexus, to show how the Client API is used (doc/client-api.md).

  export NEXUS_URL=https://nexus.example.com
  example-client.py sign-in <code>       prints the token of this new device
  export NEXUS_TOKEN=<token>
  example-client.py listen               waits for a call, accepts it and prints the link
  example-client.py call <login name>    calls somebody and prints the link when they accept

Only the Python standard library. One thing at a time, to stay short: a real client reads the stream
while it sends requests.
"""

import json
import os
import random
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid

API = os.environ.get("NEXUS_URL", "http://127.0.0.1:8090").rstrip("/") + "/api/v1/"
OVER = {"busy", "unavailable", "missed", "declined", "cancelled", "failed", "ended"}


class Refused(Exception):
    """The server understood the request and said no. `problem` says why."""

    def __init__(self, status, problem):
        super().__init__(f"{status} {problem.get('type', '')} {problem.get('title', '')}")
        self.status, self.problem = status, problem


def open_request(method, path, body=None, timeout=10):
    headers = {"Accept": "application/json, text/event-stream"}
    if token := os.environ.get("NEXUS_TOKEN"):
        headers["Authorization"] = f"Bearer {token}"
    if body is not None:
        headers["Content-Type"] = "application/json"
    data = None if body is None else json.dumps(body).encode()
    return urllib.request.urlopen(
        urllib.request.Request(API + path, data, headers, method=method), timeout=timeout
    )


def send(method, path, body=None):
    """Repeats a request whose result is not known. Every request of this API may be repeated."""
    for attempt in range(5):
        wait = 2**attempt
        try:
            with open_request(method, path, body) as answer:
                return json.loads(answer.read() or b"null")
        except urllib.error.HTTPError as error:
            try:
                problem = json.loads(error.read())
            except ValueError:
                problem = {}  # From a proxy, not from Nexus.
            if error.code not in (429, 502, 503, 504):
                raise Refused(error.code, problem) from None
            wait = int(error.headers.get("Retry-After") or wait)
        except OSError:
            pass  # No connection, or no answer in time.
        time.sleep(wait)
    sys.exit("The server cannot be reached.")


def situations():
    """Yields what is true now, each time that something has changed."""
    stream, known, wait = uuid.uuid4(), -1, 1
    while True:
        try:
            # The heartbeat comes every 5 seconds. 12 seconds of silence: the connection is broken.
            with open_request("GET", f"events?stream={stream}", timeout=12) as events:
                event = ""
                for line in events:
                    name, _, value = line.decode().rstrip("\n").partition(": ")
                    if name == "event":
                        event = value
                    if name != "data" or event == "heartbeat":
                        continue
                    if event == "sync":
                        known = -1  # Whatever we knew may be out of date.
                    elif event != "call" or json.loads(value)["revision"] <= known:
                        continue
                    wait, now = 1, send("GET", "calls/current")
                    if now["revision"] > known:
                        known = now["revision"]
                        yield now["current"]
        except urllib.error.HTTPError as error:
            if error.code == 401:
                sys.exit("This device is signed out.")
            wait = int(error.headers.get("Retry-After") or wait)
        except OSError:
            pass
        time.sleep(wait * random.uniform(0.5, 1))
        wait = min(wait * 2, 10)


def follow(call_id):
    """Prints the states of a call, and the link when there is one."""
    shown = None
    for call in situations():
        if call is None or call["id"] != call_id:  # Over, so ask how it ended.
            call = send("GET", f"calls/{call_id}")["call"]
        if call["state"] != shown:
            shown = call["state"]
            print(shown, flush=True)
        if shown == "ready":
            # Whoever has the link can enter the meeting. Open it; do not store it.
            print(send("POST", f"calls/{call_id}/join")["url"], flush=True)
            return
        if shown in OVER:
            return


def listen():
    for call in situations():
        if call and call["role"] == "recipient" and call["state"] in ("connecting", "ringing"):
            print(f"{call['otherUser']['displayName']} calls ({call['type']})", flush=True)
            try:
                send("POST", f"calls/{call['id']}/ringing")  # The caller now hears that it rings.
                send("POST", f"calls/{call['id']}/accept")
            except Refused as refused:  # For example answered on another device.
                print(refused)
                continue
            return follow(call["id"])


def call(login_name):
    found = send("GET", "users?search=" + urllib.parse.quote(login_name))["users"]
    user = next((user for user in found if user["loginName"].lower() == login_name.lower()), None)
    if user is None:
        sys.exit("There is nobody with this login name.")
    # The same ID for every attempt: so one wish never becomes two calls.
    start = {"requestId": str(uuid.uuid4()), "userId": user["id"], "type": "audio"}
    follow(send("POST", "calls", start)["call"]["id"])


def main():
    try:
        match sys.argv[1:]:
            case ["sign-in", code]:
                print(send("POST", "devices", {"code": code, "deviceName": "Example"})["token"])
            case ["listen"]:
                listen()
            case ["call", login_name]:
                call(login_name)
            case _:
                sys.exit(__doc__)
    except Refused as refused:
        sys.exit(str(refused))


if __name__ == "__main__":
    main()
