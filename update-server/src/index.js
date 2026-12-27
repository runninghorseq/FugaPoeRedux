/**
 * The PoeRedux update server: releases of the app, kept in R2.
 *
 * Anyone can read published releases and download their files. Only the holder of
 * ADMIN_TOKEN can create, change, publish or delete them. The app reads
 * /v1/releases/latest, which answers in the shape of GitHub's "latest release", so the
 * app reads both with the same code.
 *
 * In the bucket:
 *   releases/<tag>.json     what a release is: name, notes, draft, prerelease, and its files
 *   assets/<tag>/<id>/<name>  the bytes of one upload; the release says which one is its file (UV-2)
 *   assets/<tag>/<name>     the same, from before uploads had an id
 *
 * A file's SHA-256 is computed here, from the bytes that reach R2, never taken from the
 * uploader: the app installs a download only if it matches this hash.
 */

const TAG = /^v\d{1,4}\.\d{1,4}\.\d{1,4}$/;
const ASSET = /^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$/;
// The program is about 23 MB. The app refuses anything over 200 MB too.
const MAX_ASSET = 200 * 1024 * 1024;

export default {
  async fetch(request, env) {
    try {
      return await route(request, env);
    } catch (e) {
      if (e instanceof Answer) return e.response;
      console.error(e);
      return json({ error: 'internal error' }, 500);
    }
  },
};

/** A response to send at once, from anywhere in the handling. */
class Answer extends Error {
  constructor(response) {
    super('answer');
    this.response = response;
  }
}

const fail = (status, error) => new Answer(json({ error }, status));

async function route(request, env) {
  const url = new URL(request.url);
  // The app accepts a file only from its exact https URL, so links name https even for a request over http.
  const origin = url.hostname === 'localhost' ? url.origin : `https://${url.host}`;
  const parts = url.pathname.split('/').filter(Boolean).map(decodeURIComponent);
  const method = request.method === 'HEAD' ? 'GET' : request.method;
  const admin = await isAdmin(request, env);

  // /v1/releases[/<tag>[/assets/<name>]]
  if (parts[0] === 'v1' && parts[1] === 'releases') {
    const [, , tag, sub, name] = parts;
    if (parts.length === 2) {
      if (method === 'GET') return listReleases(env, admin);
    } else if (tag === 'latest' && parts.length === 3) {
      if (method === 'GET') return latest(request, env, origin);
    } else if (parts.length === 3) {
      checkTag(tag);
      if (method === 'GET') return json(view(await readVisible(env, tag, admin), origin));
      needAdmin(admin);
      if (method === 'PUT') return putRelease(request, env, tag, origin, false);
      if (method === 'PATCH') return putRelease(request, env, tag, origin, true);
      if (method === 'DELETE') return deleteRelease(env, tag);
    } else if (sub === 'assets' && parts.length === 5) {
      checkTag(tag);
      checkAsset(name);
      needAdmin(admin);
      if (method === 'PUT') return putAsset(request, env, tag, name, origin);
      if (method === 'DELETE') return deleteAsset(env, tag, name, origin);
    }
    return methodNotAllowed(parts);
  }

  // /download/<tag>/<name>: the bytes, as the app downloads them.
  if (parts[0] === 'download' && parts.length === 3 && method === 'GET') {
    const [, tag, name] = parts;
    checkTag(tag);
    checkAsset(name);
    const release = await readVisible(env, tag, admin);
    if (!release.assets[name]) throw fail(404, 'no such file');
    return download(request, env, keyOf(tag, name, release.assets[name]), name);
  }

  // /releases/<tag>: a page for a person, which the app opens when it cannot install.
  if (parts[0] === 'releases' && parts.length === 2 && method === 'GET') {
    checkTag(parts[1]);
    return page(view(await readVisible(env, parts[1], false), origin));
  }

  if (parts.length === 0 && method === 'GET') {
    return json({ service: 'poeredux-updates', latest: `${origin}/v1/releases/latest` });
  }
  throw fail(404, 'not found');
}

function methodNotAllowed() {
  return json({ error: 'method not allowed' }, 405);
}

// --- reading -------------------------------------------------------------

async function readRelease(env, tag) {
  const object = await env.RELEASES.get(`releases/${tag}.json`);
  return object ? object.json() : null;
}

/** A release the caller may see: drafts only for the admin. Anyone else gets the same 404 as for a missing one. */
async function readVisible(env, tag, admin) {
  const release = await readRelease(env, tag);
  if (!release || (release.draft && !admin)) throw fail(404, 'no such release');
  return release;
}

async function allReleases(env) {
  const releases = [];
  let cursor;
  do {
    const page = await env.RELEASES.list({ prefix: 'releases/', cursor });
    for (const object of page.objects) {
      const release = await readRelease(env, object.key.slice('releases/'.length, -'.json'.length));
      if (release) releases.push(release);
    }
    cursor = page.truncated ? page.cursor : undefined;
  } while (cursor);
  return releases.sort((a, b) => compareTags(b.tag, a.tag));
}

async function listReleases(env, admin) {
  const releases = (await allReleases(env)).filter((r) => admin || !r.draft);
  return json(releases.map((r) => view(r, null)));
}

/**
 * The newest published release that is not a pre-release, in the shape of GitHub's answer.
 * Version 1.2.5 often fails to replace itself and crashes. Without a file, its Update button opens the page of the
 * release instead (SU-10). It calls itself "PoeRedux", and every later version "PoeRedux/<version>".
 */
async function latest(request, env, origin) {
  const release = (await allReleases(env)).find((r) => !r.draft && !r.prerelease);
  if (!release) throw fail(404, 'no release yet');
  const answer = gitHubShape(release, origin);
  if (request.headers.get('User-Agent') === 'PoeRedux') answer.assets = [];
  // Private: a shared cache could give the answer for one version to another.
  return json(answer, 200, { 'Cache-Control': 'private, max-age=60', Vary: 'User-Agent' });
}

function gitHubShape(release, origin) {
  return {
    tag_name: release.tag,
    name: release.name,
    html_url: `${origin}/releases/${release.tag}`,
    draft: release.draft,
    prerelease: release.prerelease,
    body: release.notes,
    published_at: release.published_at,
    assets: Object.entries(release.assets).map(([name, a]) => ({
      name,
      size: a.size,
      digest: `sha256:${a.sha256}`,
      browser_download_url: `${origin}/download/${release.tag}/${encodeURIComponent(name)}`,
    })),
  };
}

/** Where the bytes of a release's file are. */
const keyOf = (tag, name, asset) => asset.key ?? `assets/${tag}/${name}`;

/** A release as this API shows it. Without an origin, the file URLs are left out (in lists). */
function view(release, origin) {
  return {
    ...release,
    assets: Object.entries(release.assets).map(([name, { key, ...a }]) => ({
      name,
      ...a,
      ...(origin ? { url: `${origin}/download/${release.tag}/${encodeURIComponent(name)}` } : {}),
    })),
  };
}

async function download(request, env, key, name) {
  const object = await env.RELEASES.get(key);
  if (!object) throw fail(404, 'no such file');
  const headers = new Headers({
    'Content-Type': 'application/octet-stream',
    'Content-Length': String(object.size),
    'Content-Disposition': `attachment; filename="${name}"`,
    ETag: object.httpEtag,
    'Cache-Control': 'public, max-age=300',
  });
  return new Response(request.method === 'HEAD' ? null : object.body, { headers });
}

// --- changing (admin) ----------------------------------------------------

async function readBody(request) {
  try {
    const body = await request.json();
    if (body && typeof body === 'object' && !Array.isArray(body)) return body;
  } catch {
    /* answered below */
  }
  throw fail(400, 'the body must be a JSON object');
}

/**
 * PUT creates or replaces a release's name, notes and flags; PATCH changes only the fields it names.
 * Files are kept either way. A new release is a draft unless the body says otherwise.
 */
async function putRelease(request, env, tag, origin, patch) {
  const body = await readBody(request);
  const old = await readRelease(env, tag);
  if (patch && !old) throw fail(404, 'no such release');

  const pick = (field, type, fallback) => {
    if (body[field] === undefined) return patch || old ? (old?.[field] ?? fallback) : fallback;
    if (typeof body[field] !== type) throw fail(400, `${field} must be a ${type}`);
    return body[field];
  };
  const now = new Date().toISOString();
  const release = {
    tag,
    name: pick('name', 'string', tag),
    notes: pick('notes', 'string', ''),
    draft: pick('draft', 'boolean', true),
    prerelease: pick('prerelease', 'boolean', false),
    created_at: old?.created_at ?? now,
    updated_at: now,
    published_at: old?.published_at ?? null,
    assets: old?.assets ?? {},
  };
  if (!release.draft) {
    // Published without a file, the app would find nothing to install and only open the page.
    if (Object.keys(release.assets).length === 0) throw fail(409, 'upload a file before publishing');
    release.published_at ??= now;
  } else {
    release.published_at = null;
  }
  await write(env, release);
  return json(view(release, origin), old ? 200 : 201);
}

async function deleteRelease(env, tag) {
  const release = await readRelease(env, tag);
  if (!release) throw fail(404, 'no such release');
  // R2 refuses a delete of an empty list.
  const files = Object.entries(release.assets).map(([name, a]) => keyOf(tag, name, a));
  if (files.length) await env.RELEASES.delete(files);
  await env.RELEASES.delete(`releases/${tag}.json`);
  return new Response(null, { status: 204 });
}

/**
 * Stores the body as a file of the release and records its size and SHA-256.
 * The file of a published release never changes under the players: unpublish first.
 * An X-Content-Sha256 header, if sent, must match, or the upload is discarded.
 * A file that was there before stays until the release names the new one: an upload that fails costs nothing (UV-2).
 */
async function putAsset(request, env, tag, name, origin) {
  const release = await readRelease(env, tag);
  if (!release) throw fail(404, 'create the release first');
  if (!release.draft) throw fail(409, 'the release is published: set draft to true before changing its files');

  const size = Number(request.headers.get('Content-Length'));
  if (!Number.isSafeInteger(size) || size <= 0) throw fail(411, 'send the file with its Content-Length');
  if (size > MAX_ASSET) throw fail(413, 'the file is larger than 200 MB');
  if (!request.body) throw fail(400, 'no file in the body');

  const key = `assets/${tag}/${crypto.randomUUID()}/${name}`;
  const [toStore, toHash] = request.body.tee();
  const digest = new crypto.DigestStream('SHA-256');
  const hashing = toHash.pipeTo(digest);
  const sized = new FixedLengthStream(size);
  const copying = toStore.pipeTo(sized.writable);
  await Promise.all([env.RELEASES.put(key, sized.readable), copying, hashing]);
  const sha256 = hex(await digest.digest);

  const expected = request.headers.get('X-Content-Sha256');
  if (expected && expected.toLowerCase() !== sha256) {
    await env.RELEASES.delete(key);
    throw fail(422, `the file arrived with SHA-256 ${sha256}, not ${expected.toLowerCase()}`);
  }

  // Read again: the release may have changed while the file was arriving.
  const now = await readRelease(env, tag);
  if (!now || !now.draft) {
    await env.RELEASES.delete(key);
    throw fail(409, 'the release was deleted or published during the upload');
  }
  const old = now.assets[name];
  now.assets[name] = { size, sha256, key, uploaded_at: new Date().toISOString() };
  now.updated_at = now.assets[name].uploaded_at;
  await write(env, now);
  if (old) await env.RELEASES.delete(keyOf(tag, name, old));
  return json(view(now, origin), 201);
}

async function deleteAsset(env, tag, name, origin) {
  const release = await readRelease(env, tag);
  if (!release || !release.assets[name]) throw fail(404, 'no such file');
  if (!release.draft) throw fail(409, 'the release is published: set draft to true before changing its files');
  const key = keyOf(tag, name, release.assets[name]);
  delete release.assets[name];
  release.updated_at = new Date().toISOString();
  await write(env, release);
  await env.RELEASES.delete(key);
  return json(view(release, origin));
}

function write(env, release) {
  return env.RELEASES.put(`releases/${release.tag}.json`, JSON.stringify(release), {
    httpMetadata: { contentType: 'application/json' },
  });
}

// --- checks --------------------------------------------------------------

async function isAdmin(request, env) {
  const header = request.headers.get('Authorization') || '';
  if (!env.ADMIN_TOKEN || !header.startsWith('Bearer ')) return false;
  // Hashing both first gives equal lengths, which timingSafeEqual needs.
  const [a, b] = await Promise.all(
    [header.slice(7), env.ADMIN_TOKEN].map((s) => crypto.subtle.digest('SHA-256', new TextEncoder().encode(s))),
  );
  return crypto.subtle.timingSafeEqual(a, b);
}

function needAdmin(admin) {
  if (!admin) throw fail(401, 'this needs the admin token');
}

function checkTag(tag) {
  if (!TAG.test(tag || '')) throw fail(400, 'a tag looks like v1.2.5');
}

function checkAsset(name) {
  if (!ASSET.test(name || '')) throw fail(400, 'a file name has letters, digits, dots, dashes and underscores');
}

function compareTags(a, b) {
  const x = a.slice(1).split('.').map(Number);
  const y = b.slice(1).split('.').map(Number);
  for (let i = 0; i < 3; i++) if (x[i] !== y[i]) return x[i] - y[i];
  return 0;
}

function hex(buffer) {
  return [...new Uint8Array(buffer)].map((b) => b.toString(16).padStart(2, '0')).join('');
}

function json(value, status = 200, headers = {}) {
  return new Response(JSON.stringify(value, null, 2), {
    status,
    headers: { 'Content-Type': 'application/json; charset=utf-8', 'Cache-Control': 'no-store', ...headers },
  });
}

// --- the page of a release -----------------------------------------------

// Pictures of the app, in public/images. They are deployed with the Worker, not kept with a release.
const PICTURES = [
  ['basic', 'Basic: zoom, map, mod colors and a clearer screen on four cards'],
  ['camera', 'Advanced: every patch, here with the options of Camera'],
  ['color-mods', 'Color Mods: dangerous map mods in red'],
  ['unique-items', 'Unique Items: an icon on the minimap for the drops you choose'],
  ['effects', 'Effects: which effects stay visible'],
];

const escape = (s) =>
  String(s).replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);

function page(release) {
  const files = release.assets
    .map(
      (a) => `<li><a href="${escape(a.url)}">${escape(a.name)}</a> (${(a.size / 1048576).toFixed(1)} MB)
<div>SHA-256</div><code>${escape(a.sha256.toUpperCase())}</code></li>`,
    )
    .join('');
  const pictures = PICTURES.map(
    ([name, text]) => `<figure><a href="/images/${name}.png"><img src="/images/${name}.png" alt="${escape(text)}" width="1120" height="740" loading="lazy"></a>
<figcaption>${escape(text)}</figcaption></figure>`,
  ).join('');
  const html = `<!doctype html><html lang="en"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>PoeRedux ${escape(release.tag)}</title>
<style>body{font:16px/1.5 system-ui,sans-serif;max-width:760px;margin:2rem auto;padding:0 16px;color:#1d1d1f;background:#fff}
pre{white-space:pre-wrap;background:#f4f4f5;padding:1rem;border-radius:8px}code{word-break:break-all}li{margin-bottom:1rem}
figure{margin:0 0 1.5rem}img{width:100%;height:auto;border-radius:8px}figcaption{font-size:.9rem;opacity:.8}
@media (prefers-color-scheme:dark){body{color:#e8e8ea;background:#17171a}pre{background:#24242a}a{color:#8ab4ff}}</style>
</head><body><h1>PoeRedux ${escape(release.name)}</h1>
<p>Download the file, then compare its SHA-256 as the README says under Installation. Open it only if it matches.</p>
<ul>${files}</ul><h2>Pictures</h2>${pictures}<h2>What is new</h2><pre>${escape(release.notes || '')}</pre></body></html>`;
  return new Response(html, { headers: { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'public, max-age=60' } });
}
