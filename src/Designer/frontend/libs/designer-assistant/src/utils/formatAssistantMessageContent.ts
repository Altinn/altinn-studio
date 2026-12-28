import DOMPurify from 'dompurify';
import { Marked } from 'marked';

function cleanSourcesFromContent(content: string): string {
  let cleaned = content;
  cleaned = cleaned.replace(/^Kilder\s*\n(?:\[Source:.*?\]\s*\n?)+/gim, '');
  cleaned = cleaned.replace(/^Sources:?\s*\n(?:\[Source:.*?\]\s*\n?)+/gim, '');
  cleaned = cleaned.replace(/^\[Source:.*?\]\s*$/gim, '');
  cleaned = cleaned.replace(/^Sources:?\s*\n(?:[-•]\s*.*?\n?)+/gim, '');
  // Single-line `SOURCES: ...` — the old prompt convention. Structured
  // sources render as chips instead; the raw line is noise.
  cleaned = cleaned.replace(/^SOURCES:.*$/gim, '');
  return cleaned.trim();
}

const markdownParser = new Marked({ gfm: true, breaks: true });

const answerPurifier = DOMPurify(window);
answerPurifier.addHook('afterSanitizeAttributes', openLinkInNewTab);

function openLinkInNewTab(element: Element): void {
  if (element.tagName !== 'A') return;
  element.setAttribute('target', '_blank');
  element.setAttribute('rel', 'noopener noreferrer');
}

export function formatAssistantMessageContent(content: string): string {
  const markdown = cleanSourcesFromContent(content);
  const html = markdownParser.parse(markdown, { async: false }) as string;
  return answerPurifier.sanitize(html).trim();
}
