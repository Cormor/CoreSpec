// Real page and bridge listener, synthetic telemetry only. The direct call
// uses the view.state reply path, which can finish after a push.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const fixture = require('./ui-fixture.cjs');

(async () => {
  const browser = await chromium.launch({executablePath: process.env.CHROMIUM, args: ['--disable-gpu']});
  try {
    const page = await browser.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(error.stack));
    await page.addInitScript(() => {
      window.__installCoreSpecChecks = ({state, onTelemetrySnapshot}) => {
        window.delivery = {
          state,
          reply: snap => onTelemetrySnapshot(snap, false, {forceTextUpdate: true}),
          frame: (frameSeq, timelineVersion, timestampMs) => ({
            ...structuredClone(sample), frameSeq, timelineVersion, timestampMs,
            timeline: [{...sample.timeline[0], timestampMs, rateSamples: [
              {timestampMs: timestampMs - 400, netDownMbps: 42, netUpMbps: 0, diskSampled: false}
            ]}],
            spikes: [{timestampMs}]
          }),
          read: () => {
            const s = state.snapshot, tick = s.timeline.at(-1);
            return [s.frameSeq, s.timelineVersion, tick?.timestampMs,
              tick?.rateSamples?.[0]?.timestampMs, s.spikes[0]?.timestampMs];
          }
        };
      };
    });
    await fixture(page, true, true, false);
    const result = await page.evaluate(() => {
      const {state, frame, reply, read} = delivery;
      const push = (data, flags) => pushMessage({type: 'telemetry', data, ...flags});
      push(frame(102, 9, 109000));
      const sequence = [read()];
      reply({...frame(101, 8, 108000), totalProcessCount: 27});
      sequence.push(read());
      const count = state.snapshot.totalProcessCount;
      push({...frame(103, 9, 109000), timestampMs: 109500, timeline: []}, {timelineUnchanged: true});
      sequence.push(read());
      push(frame(103, 8, 108000), {forceRefresh: true});
      const force = read();
      // Same generation and frame sequence, but history advanced after clock correction.
      push(frame(103, 10, 99000));
      const corrected = read();
      state.streamState = 'REPLAY';
      reply({...frame(0, 7, 107000), isReplay: true, replayOffsetSec: 2});
      const replay = read();
      state.streamState = 'LIVE';
      reply(frame(104, 6, 106000));
      const live = read();
      reply(frame(105, undefined, 110000));
      const legacy = state.snapshot.timeline.at(-1).timestampMs;
      push(frame(106, 15, 115000));
      return {sequence, count, force, corrected, replay, live, legacy};
    });
    const latest = [102, 9, 109000, 108600, 109000];
    assert.deepEqual(result.sequence, [latest, latest, [103, ...latest.slice(1)]]);
    assert.equal(result.count, 27, 'the late view reply still supplies its projection');
    assert.deepEqual(result.force, [103, ...latest.slice(1)]);
    assert.deepEqual(result.corrected, [103, 10, 99000, 98600, 99000]);
    assert.deepEqual(result.replay, [0, 7, 107000, 106600, 107000]);
    assert.deepEqual(result.live, [104, 6, 106000, 105600, 106000]);
    assert.equal(result.legacy, 110000);

    await page.reload();
    await page.waitForSelector('#procTableBody tr[data-key]', {timeout: 3500});
    assert.deepEqual(await page.evaluate(() => {
      pushMessage({type: 'telemetry', data: delivery.frame(1, 1, 101000)});
      return delivery.read();
    }), [1, 1, 101000, 100600, 101000]);
    assert.deepEqual(errors, []);
    console.log('timeline-delivery: late reply, omitted history, force, clock, replay and reload passed');
  } finally {
    await browser.close();
  }
})().catch(error => { console.error(error); process.exitCode = 1; });
