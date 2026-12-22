"""A chunk of a chunked upload must fit under every body limit between the browser and the api.

Release 2 of the large-uploads work sends a file in 8 MiB chunks, each its own request. The design depends on every
chunk request being smaller than the limits that already exist, so that no limit has to be raised for it:

  - Kestrel's request body cap in the host module (``FrameworkCapBytes``, 12 MiB);
  - nginx's ``client_max_body_size`` on the api server blocks (15m).

These tests read the C# constants and the nginx template as TEXT, so raising the chunk size, or lowering either
limit, without the others fails here instead of failing a 2 GB upload at the 100th chunk. The overhead allowance
is 64 KB: the HTTP headers and framing around the body.
"""

import pathlib
import re
import unittest

REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
CONSTS = REPO_ROOT / "src" / "HealthcareSupport.CaseEvaluation.Domain.Shared" / "AppointmentDocuments" / "UploadSessionConsts.cs"
HOST_MODULE = REPO_ROOT / "src" / "HealthcareSupport.CaseEvaluation.HttpApi.Host" / "CaseEvaluationHttpApiHostModule.cs"
NGINX = REPO_ROOT / "docker" / "nginx-proxy" / "default.conf.template"

OVERHEAD_BYTES = 64 * 1024


def eval_product(expression):
    """Evaluates '8 * 1024 * 1024' or '12L * 1024 * 1024' (digits, optional L, and '*' only)."""
    parts = [p.strip().rstrip("lL") for p in expression.split("*")]
    if not parts or not all(p.isdigit() for p in parts):
        raise ValueError("not a plain product: " + expression)
    product = 1
    for p in parts:
        product *= int(p)
    return product


def chunk_size_bytes():
    match = re.search(r"const int ChunkSizeBytes = ([0-9 *]+);", CONSTS.read_text(encoding="utf-8"))
    assert match, "ChunkSizeBytes not found in UploadSessionConsts.cs"
    return eval_product(match.group(1))


def kestrel_cap_bytes():
    match = re.search(r"const long FrameworkCapBytes = ([0-9L *]+);", HOST_MODULE.read_text(encoding="utf-8"))
    assert match, "FrameworkCapBytes not found in the host module"
    return eval_product(match.group(1))


def server_blocks(text):
    """Yields (server_name line, block text) for every top-level server { } block."""
    for match in re.finditer(r"^server\s*\{", text, re.MULTILINE):
        depth = 0
        for i in range(match.end() - 1, len(text)):
            if text[i] == "{":
                depth += 1
            elif text[i] == "}":
                depth -= 1
                if depth == 0:
                    block = text[match.start():i + 1]
                    name = re.search(r"^\s*server_name\s+([^;]+);", block, re.MULTILINE)
                    yield (name.group(1).strip() if name else ""), block
                    break


def body_limit_bytes(block):
    match = re.search(r"^\s*client_max_body_size\s+(\d+)([kKmMgG]?);", block, re.MULTILINE)
    assert match, "no client_max_body_size in block"
    unit = {"": 1, "k": 1024, "m": 1024 ** 2, "g": 1024 ** 3}[match.group(2).lower()]
    return int(match.group(1)) * unit


def fits_under(chunk_bytes, limit_bytes):
    return chunk_bytes + OVERHEAD_BYTES < limit_bytes


def api_blocks():
    found = [(n, b) for n, b in server_blocks(NGINX.read_text(encoding="utf-8")) if "*.api." in n]
    assert found, "the api server block was not found in the nginx template"
    return found


class ChunkedUploadLimitsTests(unittest.TestCase):
    def test_the_values_are_read_correctly(self):
        # Pins the parsers, so a refactor of the constants cannot make the checks below pass on nothing.
        self.assertEqual(chunk_size_bytes(), 8 * 1024 * 1024)
        self.assertEqual(kestrel_cap_bytes(), 12 * 1024 * 1024)
        self.assertEqual(body_limit_bytes(api_blocks()[0][1]), 15 * 1024 * 1024)

    def test_a_chunk_and_its_overhead_fit_under_the_kestrel_cap(self):
        self.assertTrue(fits_under(chunk_size_bytes(), kestrel_cap_bytes()))

    def test_a_chunk_and_its_overhead_fit_under_nginx_on_every_api_server_block(self):
        for name, block in api_blocks():
            self.assertTrue(fits_under(chunk_size_bytes(), body_limit_bytes(block)), name)

    def test_the_comparison_fails_for_a_chunk_that_is_too_big(self):
        # Negative control: a chunk the size of the limit, or just inside it without room for headers, does not fit.
        self.assertFalse(fits_under(kestrel_cap_bytes(), kestrel_cap_bytes()))
        self.assertFalse(fits_under(kestrel_cap_bytes() - 1024, kestrel_cap_bytes()))
        self.assertTrue(fits_under(kestrel_cap_bytes() - 2 * OVERHEAD_BYTES, kestrel_cap_bytes()))

    def test_eval_product_refuses_anything_but_a_product_of_numbers(self):
        with self.assertRaises(ValueError):
            eval_product("__import__('os')")


if __name__ == "__main__":
    unittest.main()
