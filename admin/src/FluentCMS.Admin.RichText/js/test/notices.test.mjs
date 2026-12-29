// The Tiptap section of THIRD-PARTY-NOTICES.md names every package esbuild reads for the bundle, at the version of
// package-lock.json, so an update of the packages cannot leave the file behind.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import { build } from "esbuild";

test("the third-party notices name the packages of the bundle at their versions", async () => {
    const { metafile } = await build({
        absWorkingDir: fileURLToPath(new URL("../", import.meta.url)),
        entryPoints: ["src/index.js"],
        bundle: true,
        format: "esm",
        platform: "browser",
        metafile: true,
        write: false,
    });
    const { packages } = JSON.parse(readFileSync(new URL("../package-lock.json", import.meta.url), "utf8"));
    const folders = new Set(Object.keys(metafile.inputs)
        .map((path) => path.match(/^.*node_modules\/(?:@[^/]+\/)?[^/]+/)?.[0])
        .filter(Boolean));
    const bundled = [...folders].map((folder) => `${folder.replace(/^.*node_modules\//, "")} ${packages[folder].version}`);

    const notices = readFileSync(new URL("../../../../../THIRD-PARTY-NOTICES.md", import.meta.url), "utf8");
    const section = notices.split(/^## /m).find((part) => part.startsWith("Tiptap, ProseMirror"));
    const listed = [...section.matchAll(/^ {2}- `(.+)` (\S+)$/gm)].map(([, name, version]) => `${name} ${version}`);

    assert.notEqual(bundled.length, 0);
    assert.deepEqual(listed.sort(), bundled.sort());
});
