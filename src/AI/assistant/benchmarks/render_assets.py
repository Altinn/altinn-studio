"""Make each PDF in assets/ from the HTML file with the same name.

Chromium writes the time into the PDF, so run it only after you change the HTML. Playwright is not a dependency
of the project, so add it to the run:

    uv run --with playwright playwright install chromium   # one time
    uv run --with playwright python -m benchmarks.render_assets
"""

from __future__ import annotations

from .planner import ASSETS_DIR


def main() -> int:
    try:
        # Not a dependency of the project, so Pyright cannot resolve it.
        from playwright.sync_api import sync_playwright  # pyright: ignore[reportMissingImports]
    except ImportError as error:
        raise SystemExit(
            "Playwright is missing. Run: uv run --with playwright python -m benchmarks.render_assets"
        ) from error

    # Leaving the block stops Playwright, which closes the browser.
    with sync_playwright() as playwright:
        page = playwright.chromium.launch().new_page()
        for source in sorted(ASSETS_DIR.glob("*.html")):
            page.goto(source.resolve().as_uri())
            page.pdf(path=source.with_suffix(".pdf"), prefer_css_page_size=True, print_background=True)
            print(f"rendered {source.with_suffix('.pdf').name}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
