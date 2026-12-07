# Vendored: @relate/relate-wasm 1.5.0

Relate, Neo4j's embedded graph database, compiled to WebAssembly. The page
one folder up (`docs/try/index.html`, served at
https://klarbefund.mabu.red/try/) imports it from here, so the site loads
nothing from another host.

- Package: [`@relate/relate-wasm`](https://www.npmjs.com/package/@relate/relate-wasm) 1.5.0
  (`npm pack @relate/relate-wasm@1.5.0`, tarball sha256
  `e9a50713fa006a5d57601151a59697db828d24205d77616e84e39f7e981a6b98`)
- Source: https://github.com/relatedb/relate
- License: Apache-2.0 (the package's `package.json`); the license text is in `LICENSE`.
- Unchanged files from the package: `relate.js`, `relate_bg.wasm`, `trap.js`,
  `snippets/relate-wasm-a53e75858bb6d8c3/js/opfs.js` (imported by `relate.js`).
  Left out: the TypeScript declarations, `opfs.js` (the worker helper) and the package README.

To update, unpack the new tarball and copy the same files over.
