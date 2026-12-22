// ehentai.js ——「作品搜索」分区里的 E-Hentai 数据源：搜画廊 → 选本子 → 批量/单本下载。
// 与 FANBOX 一样只做搜索与下载，不含媒体库浏览：下好的画廊落在磁盘的媒体库目录里。
// 工具栏（来源下拉 + 输入框 + 查询）由 search.js 统一提供，本模块只负责两个结果面板：
//   ehListPane   搜索结果：画廊网格 + 卡内按钮选择 + 批量下载（下拉到底翻页）
//   ehDetailPane 单本画廊内容：标签字段 + 整本图片网格（按页码逐张加载）；下载 / 打开在共用工具栏上
// 层级只有两级（搜索即出画廊，没有 FANBOX 那种「作家」中间层）。
let ehItems = [];          // 已加载的画廊（跨分页累积）
let ehSel = new Set();     // 选中待下载的画廊，键为 "gid:token"
let ehPaging = null;       // { next, hasMore, loading, io }
let ehGen = 0;             // 请求代际：新一轮搜索即作废在途请求
let ehDetailGen = 0;       // 详情单独一套代际，免得作废列表的下拉翻页监听
let ehLevel = 'results';   // 当前层级：results / detail
let ehKeyword = '';        // 当前搜索词（翻页要带着）
let ehGridScroll = 0;      // 进详情前网格的滚动位置，返回时恢复

// 站上的图统一走服务端代理：浏览器直连受跨域/代理设置影响，里站的图还要带登录 cookie
const ehImg = (url) => '/api/eh/image?url=' + enc(url);
const ehKey = (g) => `${g.gid}:${g.token}`;

// ---------- 面板骨架 ----------

// 由 search.js 搭建搜索区时调用一次
function ehBuildPanes(host) {
  ehResetState();
  const wrap = el('div'); wrap.id = 'ehResult';
  const lp = el('div'); lp.id = 'ehListPane';
  const dp = el('div'); dp.id = 'ehDetailPane'; dp.style.display = 'none';
  wrap.append(lp, dp);
  host.appendChild(wrap);
}

function ehResetState() {
  if (ehPaging && ehPaging.io) ehPaging.io.disconnect();
  ehStopDetail(ehDetail);
  ehDetail = null;
  ehPaging = null;
  ehItems = []; ehSel = new Set();
  ehLevel = 'results'; ehKeyword = ''; ehGridScroll = 0;
  ehGen++; ehDetailGen++;
}

function ehShowPane(level) {
  ehLevel = level;
  // 离开详情就别再为看不见的图 / 下一页发请求（同 fbShowPane）
  if (level !== 'detail') ehStopDetail(ehDetail);
  $('ehListPane').style.display = level === 'results' ? '' : 'none';
  $('ehDetailPane').style.display = level === 'detail' ? '' : 'none';
  ehUpdateToolbarBtns();
}

const ehShowListPane = () => ehShowPane('results');
const ehShowDetailPane = () => ehShowPane('detail');

// 工具栏上属于本来源的三颗按钮（返回 / 下载 / 打开）只在详情层出现（搜索结果已是最外层）。
// 下载与打开要等画廊信息取到（ehDetail.g）才显示；已入库/下载中的「下载」转成禁用的状态按钮。
function ehUpdateToolbarBtns() {
  const detail = ehLevel === 'detail';
  const b = $('ehBackBtn');
  if (b) { b.textContent = '返回'; b.onclick = ehGoBackToList; b.style.display = detail ? '' : 'none'; }
  const g = detail && ehDetail ? ehDetail.g : null;
  const o = $('ehOpenBtn');
  if (o) {
    o.style.display = g ? '' : 'none';
    // 地址由服务端按配置的站点（表站 / 里站）拼好（/api/eh/search、/api/eh/gallery 的 pageUrl），前端不写死域名
    if (g) o.href = g.pageUrl || '';
  }
  const d = $('ehDlPostBtn');
  if (!d) return;
  if (!g) { d.style.display = 'none'; return; }
  const done = g.state === '已品悦';
  const busy = g.state === '下载中' || g.state === '已下载';
  d.style.display = '';
  d.textContent = done ? '已下载' : (busy ? g.state : '下载');
  d.disabled = done || busy;
  d.classList.toggle('primary', !(done || busy));
}

// 工具栏「下载」：只入队当前详情这一本
async function ehDownloadDetail() {
  const btn = $('ehDlPostBtn');
  const g = ehDetail && ehDetail.g;
  if (!g || !btn || btn.disabled) return;
  const key = ehKey(g);
  await ehDownloadOne(key, btn);
  // 入队成功时 ehEnqueueNow 会把 ehItems 里的状态改成「下载中」，按钮跟着转成禁用态
  const it = ehItems.find(x => ehKey(x) === key);
  if (it && it.state) g.state = it.state;
  ehUpdateToolbarBtns();
}

// 从详情返回：网格与已翻页数据都还在 DOM 里，恢复计数行与滚动位置即可
function ehGoBackToList() {
  ehShowListPane();
  ehUpdateCount();
  window.scrollTo(0, ehGridScroll);
}

function ehUpdateCount() {
  const more = ehPaging && ehPaging.hasMore ? '（下拉加载更多）' : '';
  $('count').textContent = ehItems.length ? `已加载 ${ehItems.length} 本画廊${more}` : '';
}

// ---------- 搜索 ----------

// 由 search.js 的「查询」按钮 / 回车触发
async function ehRunSearch() {
  const raw = ($('sId') && $('sId').value.trim()) || '';
  if (!raw) return;
  const gen = ++ehGen;
  ehKeyword = raw;
  ehItems = []; ehSel = new Set();
  if (ehPaging && ehPaging.io) ehPaging.io.disconnect();
  ehPaging = { next: '', hasMore: true, loading: false, io: null };

  ehShowListPane();
  const box = $('ehListPane');
  box.innerHTML = '<div class="empty"><span class="spin"></span> 正在搜索画廊…</div>';
  $('count').textContent = '';

  const first = await ehFetch(gen, '');
  if (gen !== ehGen || !first) return;
  box.innerHTML = '';
  if (!first.length) { box.appendChild(el('div', 'empty', '没有匹配的画廊')); return; }

  // 选择操作条：已选计数 + 全选 / 清空 / 下载选中（同 FANBOX 作家主页）
  const selbar = el('div', 'toolbar fb-selbar');
  const info = el('div', 'fb-selinfo'); info.id = 'ehSelInfo';
  const all = el('button', 'icon-btn', '全选'); all.onclick = () => ehSelectAll(true);
  const none = el('button', 'icon-btn', '清空'); none.onclick = () => ehSelectAll(false);
  const dl = el('button', 'icon-btn primary', '下载选中'); dl.id = 'ehDlBtn'; dl.onclick = ehDownloadSelected;
  selbar.append(info, all, none, dl);
  box.appendChild(selbar);

  const grid = el('div', 'grid cards'); grid.id = 'ehGrid'; box.appendChild(grid);
  ehAppend(grid, first);
  ehSetupPaging(gen, grid, box);
  ehUpdateSelInfo();
}

async function ehFetch(gen, next) {
  const q = new URLSearchParams();
  q.set('q', ehKeyword);
  if (next) q.set('next', next);
  let d;
  try { d = await api('/api/eh/search?' + q); }
  catch (e) { if (gen === ehGen && !next && e.message !== 'unauth') showLoadFailed($('ehListPane')); return null; }
  if (gen !== ehGen) return null;
  if (d.error) {
    // 首页出错整页换成提示；后续页出错就停在已加载的部分，不把网格冲掉
    if (next) { if (ehPaging) ehPaging.hasMore = false; ehUpdateCount(); return []; }
    const pane = $('ehListPane');
    pane.innerHTML = ''; pane.appendChild(el('div', 'empty', d.error));
    return null;
  }
  const items = d.items || [];
  if (ehPaging) { ehPaging.next = d.next || ''; ehPaging.hasMore = !!d.next; }
  ehItems = ehItems.concat(items);
  ehUpdateCount();
  return items;
}

// 下拉到底自动加载下一页（站点是游标翻页，带上一页返回的 next）
function ehSetupPaging(gen, grid, box) {
  const pg = ehPaging;
  if (!pg || !pg.hasMore) return;
  const sentinel = el('div'); sentinel.style.height = '1px'; box.appendChild(sentinel);
  pg.io = pagedObserver(sentinel, async () => {
    if (pg.loading || !pg.hasMore) return;
    pg.loading = true;
    const more = await ehFetch(gen, pg.next);
    pg.loading = false;
    if (gen !== ehGen) return;
    if (!more) return false;   // 这页没取到：隔一会儿再试
    if (more.length) ehAppend(grid, more);
    if (!pg.hasMore) sentinel.remove();
  }, () => gen === ehGen && pg.hasMore);
}

function ehAppend(grid, items) {
  const frag = document.createDocumentFragment();
  items.forEach(g => frag.appendChild(ehMakeCard(g)));
  grid.appendChild(frag);
}

// 画廊卡：结构与 FANBOX 作品卡一致——封面占 2/3，底部标题 + 常驻操作按钮行。
// 未下载：[选择/已选] [下载]；已入库/下载中：禁用的状态按钮。点卡片本体进详情。
function ehMakeCard(g) {
  const done = g.state === '已品悦';
  const busy = g.state === '下载中' || g.state === '已下载';
  const key = ehKey(g);
  const picked = ehSel.has(key);
  const c = el('div', 'card mk' + (done || busy ? ' dim' : '') + (picked ? ' picked' : ''));
  c.dataset.id = key;

  const cov = el('div', 'cover');
  if (g.cover) { const img = el('img'); img.loading = 'lazy'; img.src = ehImg(g.cover); cov.appendChild(img); }
  if (g.category) cov.appendChild(el('div', 'badge type', g.category));
  if (g.files) cov.appendChild(el('div', 'badge rj', g.files + ' 页'));
  if (done || busy) cov.appendChild(el('div', 'badge lib', done ? '已下载' : g.state));
  c.appendChild(cov);

  const foot = el('div', 'mk-foot');
  foot.appendChild(el('div', 'wt', g.title || String(g.gid)));
  const acts = el('div', 'mcard-actions');
  if (done || busy) {
    const st = el('button', null, done ? '已下载' : g.state); st.disabled = true;
    acts.appendChild(st);
  } else {
    const selBtn = el('button', picked ? 'primary' : null, picked ? '已选' : '选择'); selBtn.dataset.role = 'pick';
    selBtn.onclick = (ev) => { ev.stopPropagation(); ehTogglePick(key, c, selBtn); };
    const dlBtn = el('button', 'primary', '下载');
    dlBtn.title = '只下载这一本';
    dlBtn.onclick = (ev) => { ev.stopPropagation(); ehDownloadOne(key, dlBtn); };
    acts.append(selBtn, dlBtn);
  }
  foot.appendChild(acts);
  c.appendChild(foot);

  c.onclick = () => ehOpenGallery(g);
  return c;
}

function ehTogglePick(key, card, btn) {
  const on = !ehSel.has(key);
  if (on) ehSel.add(key); else ehSel.delete(key);
  if (card) card.classList.toggle('picked', on);
  if (btn) { btn.textContent = on ? '已选' : '选择'; btn.classList.toggle('primary', on); }
  ehUpdateSelInfo();
}

const ehSelectable = (g) => g.state !== '已品悦' && g.state !== '下载中' && g.state !== '已下载';

function ehSelectAll(on) {
  ehSel = new Set();
  if (on) ehItems.forEach(g => { if (ehSelectable(g)) ehSel.add(ehKey(g)); });
  // 就地改选中描边与卡内按钮文案，不整格重建
  cardMap($('ehGrid')).forEach((c, key) => {
    const on2 = ehSel.has(key);
    c.classList.toggle('picked', on2);
    const b = c.querySelector('[data-role=pick]');
    if (b) { b.textContent = on2 ? '已选' : '选择'; b.classList.toggle('primary', on2); }
  });
  ehUpdateSelInfo();
}

function ehUpdateSelInfo() {
  const info = $('ehSelInfo'); if (info) info.textContent = `已选 ${ehSel.size} 本`;
  const btn = $('ehDlBtn'); if (btn) btn.disabled = ehSel.size === 0;
}

// ---------- 画廊详情 ----------

// 详情页当前这本的状态。图片清单来自画廊列表页（每页 20 张），下拉到哪儿才要哪一页。
// 网格里每格显示该页的真图（站点显示图），按页码顺序逐张加载：
// 站点给的缩略图是 20 张拼一张的雪碧图（约 400KB），整张下完才裁得出任何一格，一批 20 张只能同时冒出来。
// 真图要消耗站点按 IP 计的看图额度，所以只取视口附近的格子、同时最多 EH_PAGE_PARALLEL 张，额度用尽（429）即停。
let ehDetail = null;   // { gid, token, total, original, p, hasMore, loading, io, urls, cells, active, pageIo, ctl, blobs, halted }

const EH_PAGE_PARALLEL = 2;

// 「按页码现解析现取大图」的服务端地址。sample=1 只要站点显示图（网格用，不取原图）。
const ehPageUrl = (im, sample) =>
  `/api/eh/page?gid=${ehDetail.gid}&token=${enc(ehDetail.token)}&page=${im.index}&key=${enc(im.key)}`
  + (sample ? '&sample=1' : '');

// 停掉一本详情的全部后台活动：下拉翻页、可见性监听、在途的图片请求，并释放已显示的图
function ehStopDetail(dt) {
  if (!dt) return;
  if (dt.io) { dt.io.disconnect(); dt.io = null; }
  if (dt.pageIo) { dt.pageIo.disconnect(); dt.pageIo = null; }
  if (dt.ctl) dt.ctl.abort();
  dt.halted = true;
  (dt.blobs || []).forEach(u => URL.revokeObjectURL(u));
  dt.blobs = [];
}

// 点画廊卡进入：先要第一页（元数据 + 前 20 张缩略图），其余随下拉补齐
async function ehOpenGallery(g) {
  const gen = ++ehDetailGen;
  ehGridScroll = window.scrollY || 0;
  ehShowDetailPane();
  const box = $('ehDetailPane');
  box.innerHTML = '<div class="empty"><span class="spin"></span> 正在获取画廊内容…</div>';
  // 标题已写在详情页里，计数行不再重复
  $('count').textContent = '';
  window.scrollTo(0, 0);

  ehStopDetail(ehDetail);
  ehDetail = { gid: g.gid, token: g.token, total: g.files || 0, original: false, p: 0, hasMore: true,
               loading: false, io: null, urls: [], cells: [], active: 0, pageIo: null,
               ctl: new AbortController(), blobs: [], halted: false, g: null };
  ehUpdateToolbarBtns();   // 上一本的「下载 / 打开」先收起，等这本的信息到了再亮

  let d;
  try { d = await api(`/api/eh/gallery?gid=${g.gid}&token=${enc(g.token)}&p=0`); }
  catch (e) { if (gen === ehDetailGen && ehLevel === 'detail' && e.message !== 'unauth') showLoadFailed(box); return; }
  if (gen !== ehDetailGen || ehLevel !== 'detail') return;
  box.innerHTML = '';
  if (d.error) { box.appendChild(el('div', 'empty', d.error)); return; }
  ehDetail.total = d.total || ehDetail.total;
  ehDetail.original = !!d.original;
  ehDetail.g = d.gallery || g;
  ehRenderGallery(box, ehDetail.g, d.images || [], !!d.hasMore, gen);
  ehUpdateToolbarBtns();
}

// 详情结构对齐媒体库详情页（.detail > .dtop > .gallery + .fields），下面再接整本图片网格。
// 「下载 / 打开」在共用搜索工具栏上（ehUpdateToolbarBtns），详情页自己不另起操作条
function ehRenderGallery(box, g, images, hasMore, gen) {
  const done = g.state === '已品悦';

  const root = el('div', 'detail');
  root.appendChild(el('h1', null, g.title || String(g.gid)));

  // 上半：封面 + 字段
  const top = el('div', 'dtop');
  const gallery = el('div', 'gallery');
  if (g.cover) {
    const main = el('img', 'main');
    main.src = ehImg(g.cover);
    gallery.appendChild(main);
  } else {
    gallery.appendChild(el('div', 'empty', '取不到封面'));
  }
  top.appendChild(gallery);

  const fields = el('div', 'fields');
  const addF = (k, node) => {
    if (node == null || node === '') return;
    fields.appendChild(el('div', 'k', k));
    const v = el('div', 'v');
    if (typeof node === 'string') v.textContent = node; else v.appendChild(node);
    fields.appendChild(v);
  };
  if (g.titleEn && g.titleEn !== g.title) addF('原名', g.titleEn);
  addF('社团/作者', g.maker || '');
  addF('分类', g.category || '');
  addF('投稿者', g.uploader || '');
  addF('投稿', g.posted || '');
  addF('评分', g.rating || '');
  addF('页数', g.files ? `${g.files} 页` : '');
  if (g.tags && g.tags.length) {
    const wrap = el('span');
    g.tags.forEach(t => wrap.appendChild(el('a', 'tag', t)));
    addF('标签', wrap);
  }
  addF('状态', done ? '已下载' : (g.state || '未下载'));
  if (g.expunged) addF('提示', '该画廊已在站点被删除，内容可能不全');
  top.appendChild(fields);
  root.appendChild(top);

  // 下半：整本图片
  root.appendChild(el('h1', 'fb-subtitle', `全部图片（${ehDetail.total || g.files || '?'} 页）`));
  const notice = el('div', 'ehnotice'); notice.id = 'ehPageNotice';
  root.appendChild(notice);
  const grid = el('div', 'ehgrid'); grid.id = 'ehPageGrid';
  root.appendChild(grid);
  const more = el('div', 'ehmore'); more.id = 'ehPageMore';
  root.appendChild(more);
  box.appendChild(root);

  // 格子进入视口上下一屏就记为「想要」，由 ehPumpPages 按页码顺序挑着取（滚走了就让给新露出来的）
  const dt = ehDetail;
  dt.pageIo = new IntersectionObserver(es => {
    es.forEach(e => { const c = e.target._ehCell; if (c) c.near = e.isIntersecting; });
    ehPumpPages(dt);
  }, { rootMargin: '600px 0px' });

  ehAppendThumbs(grid, images);
  ehDetail.hasMore = hasMore;
  ehSetupDetailPaging(gen, grid, more);
}

function ehAppendThumbs(grid, images) {
  const dt = ehDetail;
  const frag = document.createDocumentFragment();
  images.forEach(im => {
    // 灯箱不取原图时与网格同一地址，点开即命中浏览器缓存，不再多耗一次额度
    dt.urls.push(ehPageUrl(im, !dt.original));
    const idx = dt.urls.length - 1;

    const cell = el('div', 'ehcell');
    // 格子沿用站点给的单格尺寸（同一本画廊内固定），真图按比例缩进格子里
    const t = el('div', 'ehthumb');
    t.style.width = (im.w || 200) + 'px';
    t.style.height = (im.h || 283) + 'px';
    t.title = im.name || ('Page ' + im.index);
    // 点开即从这一页起翻；urls 是活数组，后面加载进来的页在灯箱里也能翻到
    t.onclick = () => LB.open(dt.urls, idx);
    const img = el('img');
    img.alt = '';
    t.appendChild(img);
    cell.appendChild(t);
    cell.appendChild(el('div', 'ehnum', String(im.index)));
    frag.appendChild(cell);

    const c = { thumb: t, img, url: ehPageUrl(im, true), near: false, state: 'idle' };
    t._ehCell = c;
    dt.cells.push(c);
    dt.pageIo.observe(t);
  });
  grid.appendChild(frag);
}

// 取下一张：视口附近、还没取过的格子里页码最小的那张。cells 按页码追加，所以 find 即按顺序
function ehPumpPages(dt) {
  while (!dt.halted && dt.active < EH_PAGE_PARALLEL) {
    const c = dt.cells.find(x => x.near && x.state === 'idle');
    if (!c) return;
    ehLoadPage(dt, c);
  }
}

async function ehLoadPage(dt, c) {
  c.state = 'loading';
  dt.active++;
  c.thumb.classList.add('loading');
  try {
    // 用 fetch 而不是直接给 img.src：要认出 429（看图额度用尽），img 的 onerror 看不到状态码
    const r = await fetch(c.url, { signal: dt.ctl.signal });
    if (r.status === 429) {
      c.state = 'idle';
      dt.halted = true;
      const n = $('ehPageNotice');
      if (n) n.textContent = 'E-Hentai 看图额度已用尽，已暂停加载图片（额度恢复后重新打开本篇即可；点格子仍可单独查看）';
      return;
    }
    if (!r.ok) throw new Error(String(r.status));
    const src = URL.createObjectURL(await r.blob());
    if (dt.halted) { URL.revokeObjectURL(src); return; }
    dt.blobs.push(src);
    await new Promise((ok, fail) => { c.img.onload = ok; c.img.onerror = fail; c.img.src = src; });
    c.state = 'done';
    c.thumb.classList.add('done');
  } catch (e) {
    if (dt.halted) return;
    c.state = 'failed';
    c.thumb.classList.add('failed');
  } finally {
    c.thumb.classList.remove('loading');
    dt.active--;
    ehPumpPages(dt);
  }
}

// 下拉到底自动加载下一列表页（每页 20 张）
function ehSetupDetailPaging(gen, grid, sentinel) {
  const dt = ehDetail;
  if (dt.io) dt.io.disconnect();
  if (!dt.hasMore) { sentinel.textContent = ''; return; }
  dt.io = pagedObserver(sentinel, async () => {
    if (dt.loading || !dt.hasMore) return;
    dt.loading = true;
    sentinel.innerHTML = '<span class="spin"></span> 正在加载更多…';
    let d;
    try {
      d = await api(`/api/eh/gallery?gid=${dt.gid}&token=${enc(dt.token)}&p=${dt.p + 1}`);
    } catch (e) { dt.loading = false; sentinel.textContent = ''; return false; }
    dt.loading = false;
    if (gen !== ehDetailGen || ehLevel !== 'detail') return;
    if (d.error) { sentinel.textContent = d.error; dt.hasMore = false; return; }
    dt.p += 1;
    dt.hasMore = !!d.hasMore;
    ehAppendThumbs(grid, d.images || []);
    sentinel.textContent = '';
  }, () => gen === ehDetailGen && ehLevel === 'detail' && ehDetail === dt && dt.hasMore);
}

// ---------- 下载 ----------

function ehDownloadSelected() {
  const btn = $('ehDlBtn');
  if (!btn || btn.disabled || !ehSel.size) return;
  return ehEnqueue([...ehSel], btn);
}

function ehDownloadOne(key, btn) {
  return ehEnqueue([key], btn);
}

// 选媒体库 → 入队 → 提示 → 就地把入队成功的画廊转为「下载中」并取消其选中
function ehEnqueue(keys, btn) { return once('ehEnqueue', () => ehEnqueueNow(keys, btn)); }
async function ehEnqueueNow(keys, btn) {
  if (!keys.length || (btn && btn.disabled)) return;
  let lib = '', folder = '';
  const t = await api('/api/downtargets');
  if (t.libs && t.libs.length) {
    const target = await pickTarget(t.libs, 'E-Hentai');
    if (!target) return;
    lib = target.lib; folder = target.folder;
  }
  const orig = btn ? btn.textContent : '';
  // 入队要现抓每本画廊的图片页清单（一本几百张图要翻十几页），比 FANBOX 慢，提示要说清
  if (btn) { btn.disabled = true; btn.textContent = '入队中…'; }
  let r;
  try {
    r = await apiPost('/api/eh/enqueue', { items: keys, lib, folder });
  } catch (e) {
    if (btn) { btn.textContent = orig; btn.disabled = false; }
    return;
  }
  if (btn) { btn.textContent = orig; btn.disabled = false; }
  if (!r.ok) { await uiAlert(r.error || '加入下载失败'); return; }
  await uiAlert(`已加入下载：${r.galleries} 本画廊 / ${r.files} 张图片` + (r.skipped ? `，跳过 ${r.skipped} 本` : ''));
  // 只把入队的那几张卡换成「下载中」的样子，其余卡片不动
  const cards = cardMap($('ehGrid'));
  keys.forEach(key => {
    const it = ehItems.find(x => ehKey(x) === key);
    if (it) it.state = '下载中';
    ehSel.delete(key);
    const c = cards.get(key);
    if (c && it) c.replaceWith(ehMakeCard(it));
  });
  ehUpdateSelInfo();
}
