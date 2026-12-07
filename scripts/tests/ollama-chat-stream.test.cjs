const { test } = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

test("an upstream error followed by EOF preserves the model error", async () => {
    const nodes = new Map();
    function node(selector) {
        if (!nodes.has(selector)) nodes.set(selector, {
            value: "hello", classList: { toggle() {} },
            addEventListener(type, callback) { this[type] = callback; }
        });
        return nodes.get(selector);
    }
    const script = fs.readFileSync(path.join(__dirname, "../../MyBlog/wwwroot/js/ai-experiments-ollama-chat.js"), "utf8");
    vm.runInNewContext(script, {
        document: { querySelector: () => ({ querySelector: node }) },
        HTMLInputElement: class {}, AbortController, URLSearchParams, TextDecoder,
        fetch: async () => new Response('event: error\ndata: {"error":"upstream_error"}\n\n')
    });
    await node("#lab-ollama-send").click();
    assert.match(node("#lab-ollama-status").textContent, /model failed/);
});
