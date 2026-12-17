import { describe, expect, it } from 'vitest';
import { formatAssistantMessageContent } from './formatAssistantMessageContent';

describe('formatAssistantMessageContent', () => {
  it('wraps plain text in a paragraph', () => {
    expect(formatAssistantMessageContent('Hello world')).toBe('<p>Hello world</p>');
  });

  it('converts single line breaks within a paragraph to <br>', () => {
    expect(formatAssistantMessageContent('line one\nline two')).toBe('<p>line one<br>line two</p>');
  });

  it('splits blank-line separated blocks into separate paragraphs', () => {
    expect(formatAssistantMessageContent('first\n\nsecond')).toBe('<p>first</p>\n<p>second</p>');
  });

  it('converts headings', () => {
    const result = formatAssistantMessageContent('# H1\n\n## H2\n\n### H3');
    expect(result).toContain('<h1>H1</h1>');
    expect(result).toContain('<h2>H2</h2>');
    expect(result).toContain('<h3>H3</h3>');
  });

  it('converts bold and italic', () => {
    const result = formatAssistantMessageContent('**bold** and *italic*');
    expect(result).toContain('<strong>bold</strong>');
    expect(result).toContain('<em>italic</em>');
  });

  it('converts bullet lists', () => {
    const result = formatAssistantMessageContent('- one\n- two');
    expect(result).toMatch(/<ul>\s*<li>one<\/li>\s*<li>two<\/li>\s*<\/ul>/);
  });

  it('converts numbered lists', () => {
    const result = formatAssistantMessageContent('1. one\n2. two');
    expect(result).toContain('<ol>');
    expect(result).toContain('<li>one</li>');
    expect(result).toContain('<li>two</li>');
    expect(result).toContain('</ol>');
  });

  it('converts inline code', () => {
    expect(formatAssistantMessageContent('use `npm test`')).toContain('<code>npm test</code>');
  });

  it('preserves fenced code blocks and escapes html inside', () => {
    const input = '```ts\nconst x = <T>() => 1;\n```';
    const result = formatAssistantMessageContent(input);
    expect(result).toContain('<pre>');
    expect(result).toContain('const x = &lt;T&gt;() =&gt; 1;');
  });

  it('converts markdown links to anchor tags', () => {
    const result = formatAssistantMessageContent('[Altinn](https://altinn.no)');
    expect(result).toContain('<a href="https://altinn.no"');
    expect(result).toContain('>Altinn</a>');
  });

  it('opens links in a new tab', () => {
    const result = formatAssistantMessageContent('[Altinn](https://altinn.no)');
    expect(result).toContain('target="_blank"');
    expect(result).toContain('rel="noopener noreferrer"');
  });

  it('strips "Kilder" sections and standalone [Source: ...] lines', () => {
    const input = 'Answer text.\n\nKilder\n[Source: doc1]\n[Source: doc2]';
    const result = formatAssistantMessageContent(input);
    expect(result).not.toContain('Kilder');
    expect(result).not.toContain('Source:');
    expect(result).toContain('Answer text.');
  });

  it('sanitizes script tags to prevent XSS', () => {
    const result = formatAssistantMessageContent('hello <script>alert(1)</script>');
    expect(result).not.toContain('<script>');
  });

  it('returns an empty string for empty input', () => {
    expect(formatAssistantMessageContent('')).toBe('');
  });

  it('removes event handler attributes from inline html', () => {
    const result = formatAssistantMessageContent('<img src=x onerror=alert(1)>');
    expect(result).not.toContain('onerror');
  });

  it('removes javascript: urls from links', () => {
    const result = formatAssistantMessageContent('[click](javascript:alert(1))');
    expect(result).not.toContain('javascript:');
  });

  it('escapes html inside inline code', () => {
    const result = formatAssistantMessageContent('`<b>raw</b>`');
    expect(result).toContain('<code>&lt;b&gt;raw&lt;/b&gt;</code>');
  });
});
