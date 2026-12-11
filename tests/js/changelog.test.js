// Verifies the release-changelog pipeline: the version in Directory.Build.props
// has a real Markdown section, the packaging extractor returns it, and the app's
// renderer produces formatted GitHub-style HTML from it.
const test = require('node:test');
const assert = require('node:assert');
const fs = require('node:fs');
const path = require('node:path');
const { execFileSync } = require('node:child_process');

const root = path.join(__dirname, '..', '..');
const md = require(path.join(root, 'SongRequestDesktopV2Rewrite', 'newui', 'markdown.js'));

function readVersion() {
  const props = fs.readFileSync(path.join(root, 'Directory.Build.props'), 'utf8');
  const match = props.match(/<Version>\s*([^<\s]+)\s*<\/Version>/);
  assert.ok(match, 'Directory.Build.props has a <Version>');
  return match[1];
}

function changelogFor(version) {
  return execFileSync(
    'python3',
    [path.join(root, 'packaging', 'release-changelog.py'), '--version', version],
    { encoding: 'utf8' }
  );
}

test('current version has a substantive changelog section', () => {
  const version = readVersion();
  assert.match(version, /^\d+\.\d+\.\d+$/);

  const section = changelogFor(version);
  assert.match(section, new RegExp('^## ' + version.replace(/\./g, '\\.') + ' - \\d{4}-\\d{2}-\\d{2}'));
  assert.match(section, /### Added/);
  assert.match(section, /### Fixed/);
  assert.ok(section.split('\n').length > 20, 'changelog should describe the release, not just a title');
  assert.match(section, /Full comparison/);
});

test('packaging extractor emits UTF-8 even under a legacy Windows code page', () => {
  // Use a known historical section with non-ASCII content: the encoding check
  // should not depend on the current release's wording.
  const section = execFileSync(
    'python3',
    [path.join(root, 'packaging', 'release-changelog.py'), '--version', '7.0.0'],
    { encoding: 'utf8', env: { ...process.env, PYTHONIOENCODING: 'cp1252' } }
  );
  assert.match(section, /→/);
  assert.match(section, /“More”/);
});

test('packaging extractor verifies the build version', () => {
  const output = execFileSync(
    'python3',
    [path.join(root, 'packaging', 'release-changelog.py'), '--verify'],
    { encoding: 'utf8' }
  );
  assert.match(output, new RegExp('^## ' + readVersion().replace(/\./g, '\\.')));
});

test('the real changelog renders as GitHub-style HTML', () => {
  const html = md.render(changelogFor(readVersion()));

  assert.match(html, /<h2 class="md-h2">/);
  assert.match(html, /<h3 class="md-h3">/);
  assert.match(html, /<ul class="md-list">/);
  assert.match(html, /<strong>/);
  assert.match(html, /<a href="https:\/\/github\.com\/CodeRebelsAlliance\/SongRequestDesktopV2Rewrite\/compare\//);
  assert.ok(!html.includes('###'), 'raw Markdown headings must not survive rendering');
  assert.ok(!html.includes('**'), 'raw Markdown emphasis must not survive rendering');
});

test('release workflow publishes the changelog section, not commit titles', () => {
  const workflow = fs.readFileSync(path.join(root, '.github', 'workflows', 'release.yml'), 'utf8');
  assert.match(workflow, /release-changelog\.py --version/);
  assert.match(workflow, /Missing changelog entry/);
  assert.ok(!/git log[^\n]*--pretty=format:"- %s"/.test(workflow),
    'release notes must not be generated from commit subjects');
});

test('Android version code matches the product version', () => {
  const [major, minor, patch] = readVersion().split('.').map(Number);
  const csproj = fs.readFileSync(
    path.join(root, 'SongRequest.Mobile', 'SongRequest.Mobile.csproj'),
    'utf8'
  );
  const match = csproj.match(/<ApplicationVersion>(\d+)<\/ApplicationVersion>/);
  assert.ok(match, 'mobile project has an ApplicationVersion');
  assert.equal(Number(match[1]), major * 10000 + minor * 100 + patch);
});
