
#!/usr/bin/env python3
"""Verify the running Bizcord API Gateway and Message Microservice."""

import argparse
import json
import sys
import urllib.error
import urllib.request


def request(url, method="GET", body=None, token=None):
    headers = {}

    if token:
        headers["Authorization"] = "Bearer " + token

    data = None

    if body is not None:
        headers["Content-Type"] = "application/json"
        data = json.dumps(body).encode("utf-8")

    req = urllib.request.Request(
        url,
        data=data,
        headers=headers,
        method=method
    )

    try:
        response = urllib.request.urlopen(req, timeout=15)
    except urllib.error.HTTPError as error:
        response = error

    with response:
        content = response.read().decode("utf-8")

        try:
            content = json.loads(content)
        except json.JSONDecodeError:
            pass

        return response.status, content


def create_token(base_url, claims):
    status, body = request(
        base_url + "/faucet",
        method="POST",
        body={"claims": claims}
    )

    if status != 200 or not isinstance(body, dict) or not body.get("value"):
        raise RuntimeError("Unable to obtain a test token.")

    return body["value"]


def main():
    parser = argparse.ArgumentParser(
        description="Bizcord API Gateway integration smoke tests."
    )

    parser.add_argument(
        "--gateway",
        default="http://localhost:8081"
    )

    parser.add_argument(
        "--service",
        default="http://localhost:8080"
    )

    args = parser.parse_args()

    gateway = args.gateway.rstrip("/")
    service = args.service.rstrip("/")

    read_token = create_token(gateway, {
        "sub": "smoke-test-user",
        "role": "member",
        "scope": "message.read"
    })

    write_token = create_token(gateway, {
        "sub": "smoke-test-user",
        "role": "member",
        "scope": "message.write"
    })

    internal_token = create_token(gateway, {
        "sub": "channel-service",
        "role": "internal-service"
    })

    message_body = {
        "channelId": "22222222-2222-4222-8222-222222222222",
        "authorId": "11111111-1111-4111-8111-111111111111",
        "content": "Gateway smoke test message"
    }

    publish_body = {
        "sender": "channel-service",
        "text": "Internal publishing smoke test"
    }

    results = []

    def check(name, url, expected, method="GET",
              body=None, token=None):

        try:
            status, _ = request(
                url,
                method=method,
                body=body,
                token=token
            )

            passed = status == expected

            if passed:
                print(f"PASS: {name} - HTTP {status}")
            else:
                print(
                    f"FAIL: {name} - "
                    f"Expected HTTP {expected}, got {status}"
                )

        except (OSError, urllib.error.URLError):
            passed = False
            print(f"FAIL: {name} - Connection error")

        results.append(passed)

    print("\n=== Gateway Routing and Authorization ===")

    messages_url = gateway + "/messages"

    check(
        "GET without token",
        messages_url,
        401
    )

    check(
        "GET with invalid token",
        messages_url,
        401,
        token="invalid-test-token"
    )

    check(
        "GET with read scope",
        messages_url,
        200,
        token=read_token
    )

    check(
        "GET with write scope",
        messages_url,
        403,
        token=write_token
    )

    check(
        "POST with read scope",
        messages_url,
        403,
        method="POST",
        body=message_body,
        token=read_token
    )

    check(
        "POST with write scope",
        messages_url,
        201,
        method="POST",
        body=message_body,
        token=write_token
    )

    print("\n=== East/West Security ===")

    endpoints = [
        (
            "Gateway",
            gateway + "/internal/messages/publish"
        ),
        (
            "Direct microservice",
            service + "/api/messages/publish"
        )
    ]

    for name, url in endpoints:

        check(
            f"{name} without token",
            url,
            401,
            method="POST",
            body=publish_body
        )

        check(
            f"{name} with invalid token",
            url,
            401,
            method="POST",
            body=publish_body,
            token="invalid-test-token"
        )

        check(
            f"{name} with member role",
            url,
            403,
            method="POST",
            body=publish_body,
            token=write_token
        )

        check(
            f"{name} with internal-service role",
            url,
            200,
            method="POST",
            body=publish_body,
            token=internal_token
        )

    passed = sum(results)
    total = len(results)

    print("\n=== Test Summary ===")
    print(f"Passed: {passed}/{total}")
    print(f"Failed: {total - passed}/{total}")

    return 0 if all(results) else 1


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (RuntimeError, OSError, urllib.error.URLError):
        print("FAIL: Unable to initialize smoke tests.")
        sys.exit(1)
