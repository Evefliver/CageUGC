const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { connect } = require("./mcp-client.cjs");

const [executable, sessionArg, output] = process.argv.slice(2);
const target = Number(sessionArg);
const root = path.join(path.dirname(executable), "Data");
const settings = path.join(root, "settings.json");
const pause = time => new Promise(resolve => setTimeout(resolve, time));
const sampleName = "cage-live-check-" + Date.now() + ".json";
const fixture = JSON.stringify({ fixture: "CageUGC migration", session: target }) + "\n";
const results = [];
const mark = (test, facts) => results.push({ test, ...facts });

(async () => {
  const client = await connect(executable, "auto");
  let original;
  let modifiedInput = false;
  try {
    const status = (await client.tool("cage_status")).data;
    assert.equal(status.session, target);
    assert.equal(status.active, true);
    mark("live worker on existing session", { version: status.version, session: status.session, sample: status.sample });
    const game = (await client.tool("cage_launch", { app: "game" })).data;
    assert.equal(game.existing, true);
    assert.equal(game.session, target);
    mark("game already present", { gamePid: game.pid });

    const inbox = path.join(root, "Exchange", "ToWorkspace");
    fs.mkdirSync(inbox, { recursive: true });
    fs.writeFileSync(path.join(inbox, sampleName), fixture);
    const incoming = (await client.tool("cage_transfer", { direction: "receive", file: sampleName })).data;
    const asset = (await client.tool("cage_ugc_inspect", { path: incoming.file })).data;
    assert.deepEqual(asset.keys, ["fixture", "session"]);
    const outgoing = (await client.tool("cage_transfer", { direction: "send", file: incoming.file })).data;
    assert.equal(fs.readFileSync(path.join(root, "Exchange", "ToHost", outgoing.file), "utf8"), fixture);
    mark("bidirectional exchange and UGC inspection", { bytes: outgoing.bytes });

    const net = (await client.tool("cage_network")).data;
    assert.equal(net.session, target);
    const runtimes = (await client.tool("cage_runtimes")).data;
    mark("live network and runtime inventory", { endpoints: net.endpoints.length, adapters: net.adapters.length,
      gameDetected: runtimes.commands.some(item => item.name === "原神" && item.detected) });

    const windows = (await client.tool("cage_windows")).data;
    const front = windows.find(window => window.foreground);
    if (front?.process !== "CageUGC") {
      mark("workbench screenshot and input", { result: "skipped", reason: "CageUGC workbench did not have foreground focus." });
      return;
    }
    const frame = await client.tool("cage_screenshot", { window: front.window });
    assert.ok(frame.image);
    fs.writeFileSync(path.join(output, "workspace-live.jpg"), Buffer.from(frame.image, "base64"));
    mark("live workbench capture", { width: frame.data.width, height: frame.data.height,
      sourceWidth: frame.data.sourceWidth, sourceHeight: frame.data.sourceHeight, captureMs: frame.data.milliseconds });
    await pause(1000);
    const ocr = (await client.tool("cage_ocr", { window: front.window })).data;
    assert.ok(ocr.recognition.words.length > 0);
    mark("live workbench OCR", { language: ocr.recognition.language, words: ocr.recognition.words.length });

    original = fs.existsSync(settings) ? fs.readFileSync(settings, "utf8") : undefined;
    const previous = original ? JSON.parse(original.replace(/^\uFEFF/, "")) : {};
    fs.writeFileSync(settings, JSON.stringify({ ...previous, allowMcpInputOnStart: true }, null, 2));
    modifiedInput = true;
    await client.tool("cage_status");
    const permission = (await client.tool("cage_input_mode", { enabled: true })).data;
    assert.equal(permission.inputAllowed, true);
    const input = (await client.tool("cage_input", { window: front.window, action: "key", value: "Tab" })).data;
    assert.equal(input.sent, 2);
    mark("authorized keyboard input on the CageUGC foreground window", { events: input.sent });
    const label = ocr.recognition.words.find(word => word.text.replace(/\s/g, "") === "设置" && word.x < ocr.frame.width * 0.25);
    if (label) {
      await pause(220);
      const x = ocr.frame.x + Math.round((label.x + label.width / 2) * ocr.frame.sourceWidth / ocr.frame.width);
      const y = ocr.frame.y + Math.round((label.y + label.height / 2) * ocr.frame.sourceHeight / ocr.frame.height);
      const click = (await client.tool("cage_input", { window: front.window, action: "click", x, y })).data;
      await pause(200);
      const settingsWindow = (await client.tool("cage_windows")).data.find(window =>
        window.foreground && window.pid === front.pid && window.title.includes("设置"));
      if (settingsWindow) {
        await client.tool("cage_input", { window: settingsWindow.window, action: "key", value: "Escape" });
        mark("mouse opens settings and Escape closes it", { events: click.sent });
      } else {
        mark("mouse input", { events: click.sent, settingsDialogConfirmed: false });
      }
    }
  } finally {
    if (modifiedInput) {
      try { await client.tool("cage_input_mode", { enabled: false }); }
      finally {
        if (original === undefined) {
          fs.writeFileSync(settings, JSON.stringify({ allowMcpInputOnStart: false }, null, 2));
        } else {
          fs.writeFileSync(settings, original);
        }
      }
    }
    client.close();
    console.log(JSON.stringify({ checks: results, count: results.length }, null, 2));
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
