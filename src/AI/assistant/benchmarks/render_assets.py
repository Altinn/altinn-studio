"""Make each PDF in assets/ from the HTML file with the same name."""

from __future__ import annotations

from .planner import ASSETS_DIR


def main() -> int:
    from playwright.sync_api import sync_playwright  # pyright: ignore[reportMissingImports]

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
