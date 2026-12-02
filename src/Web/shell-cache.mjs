import { readdir, readFile, writeFile } from "node:fs/promises";
import { createHash } from "node:crypto";
import path from "node:path";
const root = path.resolve("../Host/wwwroot");
const assets = (await readdir(path.join(root, "assets"))).map(
  (name) => "/assets/" + name,
);
const files = [
  "/index.html",
  "/manifest.webmanifest",
  "/icon.png",
  "/icon-large.png",
  ...assets,
];
const hash = createHash("sha256");
for (const file of files) hash.update(await readFile(path.join(root, file)));
const cache = "daglicht-shell-" + hash.digest("hex").slice(0, 14);
await writeFile(
  path.join(root, "sw.js"),
  `
const CACHE=${JSON.stringify(cache)}, FILES=${JSON.stringify(files)};
self.addEventListener('install',event=>event.waitUntil(caches.open(CACHE).then(c=>c.addAll(FILES)).then(()=>self.skipWaiting())));
self.addEventListener('activate',event=>event.waitUntil(caches.keys().then(keys=>Promise.all(keys.filter(k=>k.startsWith('daglicht-shell-')&&k!==CACHE).map(k=>caches.delete(k)))).then(()=>self.clients.claim())));
self.addEventListener('fetch',event=>{
  const u=new URL(event.request.url);
  if(event.request.method!=='GET'||u.origin!==location.origin||u.pathname.startsWith('/api/'))return;
  if(event.request.mode==='navigate'){event.respondWith(fetch(event.request).catch(()=>caches.open(CACHE).then(c=>c.match('/index.html'))));return;}
  if(FILES.includes(u.pathname))event.respondWith(caches.open(CACHE).then(c=>c.match(u.pathname)).then(r=>r||fetch(event.request)));
});
`,
);
