// node --test scripts/: every relative link in the tracked Markdown files points at a file that exists (M2.0).
// Documents are moved and renamed over time; this keeps the README and the guides from pointing nowhere.
// Web links and in-page anchors are not followed.
import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { existsSync, readFileSync } from 'node:fs'
import { dirname, join, normalize } from 'node:path'
import { test } from 'node:test'
import { root } from './dotnet.mjs'

const tracked = execFileSync('git', ['ls-files', '*.md'], { cwd: root, encoding: 'utf8' }).split(/\r?\n/).filter(Boolean)

/** The relative link targets in a Markdown text, without code blocks and inline code (they hold examples). */
export function relativeLinks(markdown) {
  const prose = markdown.replace(/```[\s\S]*?```/g, '').replace(/`[^`\n]*`/g, '')
  return [...prose.matchAll(/\]\(([^)\s]+)\)/g)]
    .map((match) => match[1])
    .filter((target) => !/^(https?:|mailto:|#)/.test(target))
    .map((target) => decodeURIComponent(target.split('#')[0]))
    .filter((target) => target !== '')
}

test('relative links are told apart from web links, anchors and code', () => {
  const links = relativeLinks('[a](docs/a.md#part) [b](https://example.org) [c](#here) `[d](no.md)`\n```\n[e](no.md)\n```\n![f](images/f.png)')
  assert.deepEqual(links, ['docs/a.md', 'images/f.png'])
})

test('every relative link in the documents points at a file that exists', () => {
  assert.ok(tracked.length > 10, 'the documents are tracked')
  const broken = []
  for (const file of tracked) {
    for (const target of relativeLinks(readFileSync(join(root, file), 'utf8'))) {
      if (!existsSync(normalize(join(root, dirname(file), target)))) broken.push(`${file} -> ${target}`)
    }
  }

  assert.deepEqual(broken, [])
})
