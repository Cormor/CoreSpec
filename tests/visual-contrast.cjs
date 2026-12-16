// Capture actual scope inks and backing pixels. A live contrast-mode change
// must repaint even a frozen gauge/timeline with an unchanged user theme.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const loadUI = require('./ui-fixture.cjs');
const { studio } = require('../scripts/capture-previews.cjs');

function inspect() {
  function rgb(css) {
    if (css.startsWith('#')) return css.slice(1).match(/../g).map(x => parseInt(x, 16));
    return css.match(/\d+(?:\.\d+)?/g).map(Number);
  }
  function contrast(fg, bg) {
    const y = ([r,g,b]) => {
      const l = c => c < 11 ? c/3294.6 : ((c/255+.055)/1.055)**2.4;
      return .2126*l(r)+.7152*l(g)+.0722*l(b)+.05;
    };
    const top = y(fg), bottom = y(bg);
    return Math.min(top/bottom,bottom/top)**-1;
  }
  const palette = CoreSpecViz.getPalette(), base = rgb(palette.canvas);
  const controls = [...document.querySelectorAll(
    '.nav-item[aria-current="page"],.seg-btn[aria-pressed="true"],.pill-chip[aria-pressed="true"]')]
    .filter(el => el.offsetWidth).map(el => {
      const style = getComputedStyle(el), bg = rgb(style.backgroundColor);
      const [,,,a = 1] = bg;
      const behind = base.map((c,i)=>bg[i]*a+c*(1-a));
      return { ratio:contrast(rgb(style.color),behind), paired:style.forcedColorAdjust === 'none' };
    });
  const corners = [canvasCore3D,canvasMemChamber,canvasDiskScope,canvasNetSpec,timelineCanvas].map(el =>
    [...el.getContext('2d').getImageData(1,1,1,1).data].slice(0,3));
  const ink = Object.fromEntries([...window.ink].map(([k,v])=>[k,contrast(rgb(v),base)]));
  return { forced:Boolean(palette.forcedColors), light:palette.isLight, base, corners, controls, ink,
    scheme:[document.documentElement.dataset.palette,document.documentElement.dataset.a11y] };
}

(async () => {
  const b = await chromium.launch({executablePath:process.env.CHROMIUM, args:['--disable-gpu']});
  try {
    const p = await b.newPage({viewport:{width:1440,height:900},colorScheme:'light'});
    const errors=[];
    p.on('pageerror', e=>errors.push(e.message));
    await p.addInitScript(() => {
      window.ink = new Map();
      const draw = CanvasRenderingContext2D.prototype.fillText;
      CanvasRenderingContext2D.prototype.fillText = function (label,...args) {
        const key = this.canvas.id;
        if (key === 'canvasDiskScope' || key === 'canvasNetSpec' || key === 'canvasMemChamber')
          window.ink.set(key + ':' + label,this.fillStyle);
        return draw.call(this,label,...args);
      };
    });
    await loadUI(p,true,true,false,studio('dark'));
    await p.evaluate(()=>document.fonts.ready);
    const menu = async label => {
      await p.click('#btnTopViewMenu');
      await p.evaluate(()=>ink.clear());
      await p.locator('.portal-menu-item').filter({hasText:label}).last().click();
    };
    const check = async (light,forced=false) => {
      await p.waitForTimeout(330);
      const result = await p.evaluate(inspect);
      assert.equal(result.forced,forced);
      assert.equal(result.light,light);
      for(const pixel of result.corners) assert.deepEqual(pixel,result.base);
      assert.ok(result.controls.length >= 4);
      for (const state of result.controls) {
        if (forced) assert.ok(state.paired);
        assert.ok(state.ratio >= 4.5, JSON.stringify(state));
      }
      for (const id of ['canvasDiskScope','canvasNetSpec','canvasMemChamber'])
        assert.ok(Object.keys(result.ink).filter(s=>s.startsWith(id+':')).length>=2, 'stale: '+id);
      for(const [label,ratio] of Object.entries(result.ink))
        assert.ok(ratio >= 4.5, JSON.stringify({label,ratio,light,forced}));
      console.log(result.scheme,light,forced,Math.min(...Object.values(result.ink)).toFixed(2));
    };
    await check(false);
    await menu('黑金深色'); await check(false);
    await menu('铂白浅色'); await check(true);
    await menu('色觉友好'); await check(true);
    await menu('冷青深色'); await check(false);
    await p.click('#btnFreeze');
    await p.waitForSelector('#appShell[data-stream-mode="paused"]');
    for (const colorScheme of ['light','dark','light']) {
      await p.evaluate(()=>ink.clear());
      await p.emulateMedia({forcedColors:'active', colorScheme});
      await check(colorScheme==='light',true);
    }
    await p.evaluate(()=>ink.clear());
    await p.emulateMedia({forcedColors:'none'});
    await check(false);
    assert.deepEqual(errors,[]);
  } finally { await b.close(); }
})().catch(error=>{console.error(error);process.exitCode=1;});
