"""The one-time download link keeps its ticket out of the proxy's logs and streams (PR-3).

`GET /api/app/document-download/{ticket}` is anonymous: the ticket in the path IS the credential for 60
seconds. nginx must (1) never write it to the access log, (2) stream the file instead of spooling it to
disk, (3) keep the response out of every cache and the link out of referers, and (4) rate limit it in a
zone of its own. All of that is configuration a later edit can drop without any build failing.

The redaction regex in the map is exercised here with Python's `re`; nginx uses PCRE and the pattern is a
plain anchored prefix, so the two agree.
"""

import pathlib
import re
import unittest

REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
TEMPLATE = REPO_ROOT / "docker" / "nginx-proxy" / "default.conf.template"
PREFIX = "/api/app/document-download/"


def strip_comments(text):
    return "\n".join(line.split("#", 1)[0] for line in text.splitlines())


def balanced(text, start):
    """The text between the brace that opens at `start` and its match."""
    depth, i = 1, start
    while depth and i < len(text):
        depth += {"{": 1, "}": -1}.get(text[i], 0)
        i += 1
    return text[start:i - 1]


def server_block(text, server_name):
    for match in re.finditer(r"(?m)^\s*server\s*\{", text):
        body = balanced(text, match.end())
        if re.search(r"(?m)^\s*server_name\s+" + re.escape(server_name) + r"\s*;", body):
            return body
    return None


def location_block(block, header):
    match = re.search(r"location\s+" + re.escape(header) + r"\s*\{", block)
    return balanced(block, match.end()) if match else None


def proxy_headers(body):
    return sorted(re.findall(r"proxy_set_header\s+(\S+)\s+(\S+);", body))


class NginxDownloadTicket(unittest.TestCase):
    def setUp(self):
        self.text = strip_comments(TEMPLATE.read_text(encoding="utf-8"))
        self.api = server_block(self.text, "*.api.${BASE_DOMAIN}")
        self.assertIsNotNone(self.api, "no *.api server block; the parser or the template changed")
        self.location = location_block(self.api, "^~ " + PREFIX)

    def test_the_log_format_logs_the_redacted_path(self):
        fmt = re.search(r"log_format\s+portal_noquery\s+(.*?);", self.text, re.DOTALL).group(1)
        self.assertIn("$portal_log_uri", fmt)
        self.assertNotRegex(fmt, r"\$uri\b")

    def test_the_map_passes_every_path_through_except_the_download_ticket(self):
        match = re.search(r"map\s+\$uri\s+\$portal_log_uri\s*\{(.*?)\}", self.text, re.DOTALL)
        self.assertIsNotNone(match, "no `map $uri $portal_log_uri`")
        body = match.group(1)
        self.assertRegex(body, r"default\s+\$uri\s*;")
        rule = re.search(r'~\*(\S+)\s+"([^"]+)"\s*;', body)
        self.assertIsNotNone(rule, "no case-insensitive redaction rule")
        pattern, replacement = rule.group(1), rule.group(2)
        for uri in (PREFIX + "abc_DEF-123", PREFIX.upper() + "abc", PREFIX + "a/b"):
            with self.subTest(uri=uri):
                self.assertRegex(uri, "(?i)" + pattern)
                self.assertEqual(replacement, PREFIX + "REDACTED")
        for uri in ("/api/app/appointments/1/documents/2/download", "/api/app/document-download", "/"):
            with self.subTest(uri=uri):
                self.assertNotRegex(uri, "(?i)" + pattern)

    def test_the_redaction_never_leaves_the_ticket_in_what_it_returns(self):
        match = re.search(r"map\s+\$uri\s+\$portal_log_uri\s*\{(.*?)\}", self.text, re.DOTALL)
        rule = re.search(r'~\*(\S+)\s+"([^"]+)"\s*;', match.group(1))
        ticket = "Zm9vYmFyLXRpY2tldC1zZWNyZXQtMTIzNDU2Nzg5MDEyMzQ"
        self.assertNotIn(ticket, rule.group(2))

    def test_the_api_block_has_a_prefix_location_for_the_link(self):
        self.assertIsNotNone(self.location, "no `location ^~ /api/app/document-download/` in the api server block")

    def test_the_location_streams_and_is_never_cached_or_referred(self):
        self.assertRegex(self.location, r"proxy_buffering\s+off\s*;")
        self.assertRegex(self.location, r'add_header\s+Cache-Control\s+"no-store"\s+always\s*;')
        self.assertRegex(self.location, r'add_header\s+Referrer-Policy\s+"no-referrer"\s+always\s*;')

    def test_hsts_is_repeated_because_a_location_add_header_drops_inherited_ones(self):
        self.assertRegex(self.location, r'add_header\s+Strict-Transport-Security\s+"max-age=\d+"\s+always\s*;')

    def test_it_has_its_own_rate_limit_zone_as_well_as_the_api_one(self):
        self.assertRegex(self.location, r"limit_req\s+zone=download_ticket_per_ip\b")
        # A limit_req in a location REPLACES the inherited ones, so the API zone must be listed again.
        self.assertRegex(self.location, r"limit_req\s+zone=api_per_ip\b")
        self.assertRegex(
            self.text,
            r"limit_req_zone\s+\$binary_remote_addr\s+zone=download_ticket_per_ip:\d+m\s+rate=\d+r/m\s*;")

    def test_it_forwards_the_same_proxy_headers_as_the_catch_all(self):
        catch_all = location_block(self.api, "/")
        self.assertIsNotNone(catch_all)
        self.assertEqual(proxy_headers(self.location), proxy_headers(catch_all))
        self.assertRegex(self.location, r"proxy_pass\s+http://api:8080\s*;")

    def test_no_other_server_block_carries_the_location(self):
        self.assertEqual(self.text.count("location ^~ " + PREFIX), 1)


BASE_DOMAIN = "portal.example.test"


def render(text):
    """The template as the container renders it (envsubst): every ${VAR} replaced. Only BASE_DOMAIN
    matters for routing; the others get harmless stand-ins."""
    rendered = text.replace("${BASE_DOMAIN}", BASE_DOMAIN)
    return re.sub(r"\$\{[A-Z_]+\}", "", rendered)


def server_names(block_header_and_body):
    match = re.search(r"(?m)^\s*server_name\s+([^;]+);", block_header_and_body)
    return match.group(1).split() if match else []


def blocks_by_name(text):
    """(names, body) for every server block, in file order."""
    out = []
    for match in re.finditer(r"(?m)^\s*server\s*\{", text):
        body = balanced(text, match.end())
        out.append((server_names(body), body))
    return out


def block_for_host(text, host):
    """nginx's choice for a Host header: an exact server_name first, else the LONGEST leading wildcard
    (`*.x`), else none here (the default server answers it)."""
    blocks = blocks_by_name(text)
    for names, body in blocks:
        if host in names:
            return body
    best, best_len = None, -1
    for names, body in blocks:
        for name in names:
            if name.startswith("*.") and host.endswith(name[1:]) and len(name) > best_len:
                best, best_len = body, len(name)
    return best


class RenderedTemplateRouting(unittest.TestCase):
    """Early-review ask b (Host_8): prove on the RENDERED template that the hosts the SPA calls for an
    office's API (and the host-scope admin.api) reach the server block that holds the ticket location."""

    def setUp(self):
        self.text = strip_comments(render(TEMPLATE.read_text(encoding="utf-8")))

    def test_every_office_api_host_and_admin_api_reach_the_ticket_location(self):
        for host in (f"admin.api.{BASE_DOMAIN}", f"falkinstein.api.{BASE_DOMAIN}", f"sandbox.api.{BASE_DOMAIN}"):
            with self.subTest(host=host):
                block = block_for_host(self.text, host)
                self.assertIsNotNone(block, f"no server block answers {host}")
                self.assertIsNotNone(location_block(block, "^~ " + PREFIX), f"{host} does not reach the ticket location")

    def test_the_auth_and_spa_hosts_do_not_serve_the_ticket_route(self):
        for host in (f"falkinstein.auth.{BASE_DOMAIN}", f"falkinstein.{BASE_DOMAIN}", f"auth.{BASE_DOMAIN}"):
            with self.subTest(host=host):
                block = block_for_host(self.text, host)
                self.assertIsNotNone(block, f"no server block answers {host}")
                self.assertIsNone(location_block(block, "^~ " + PREFIX))

    def test_rendering_left_no_unreplaced_variable(self):
        self.assertNotIn("${", self.text)


if __name__ == "__main__":
    unittest.main()
