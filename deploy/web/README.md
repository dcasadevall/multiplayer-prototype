# Hosting the WebGL build

The browser build is a static site, so any static host works. These notes cover Vercel,
which is where `concurrent-minds.dev` lives.

## Why the headers matter

The player is built with `WebGLCompressionFormat.Gzip` (see `Client/Assets/Scripts/Editor/WebGLBuilder.cs`).
Unity emits pre-compressed files ending in `.gz` and expects the server to serve them with a
`Content-Encoding: gzip` header and the *uncompressed* content type. Without that the browser
hands Unity a gzip blob it cannot parse, and the player fails on load with a streaming or
"magic word" error rather than anything that points at compression.

`vercel.json` in this directory sets those headers. Brotli would be smaller but needs
per-request negotiation, which a static host does not do for pre-compressed files.

## Deploying standalone

```shell
# from the repo root, after a build
cp deploy/web/vercel.json Client/Builds/WebGL/
cd Client/Builds/WebGL && vercel deploy --prod
```

## Deploying inside an existing Next.js site

Copy the build into the site's `public/` directory and merge the `headers` array from
`vercel.json` into the site's own config:

```shell
cp -R Client/Builds/WebGL <site>/public/play
```

The game then lives at `/play/index.html`. Paths inside Unity's generated `index.html`
are relative, so it works from a subdirectory without edits.

## The server it talks to

The build connects to the WebSocket endpoint baked into `GameSettings.asset`
(`wss://multiplayer-prototype.fly.dev/ws`). That server also serves UDP for desktop
builds; see the root README's "Transports" section.
