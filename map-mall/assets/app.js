/* 淘街 · 地图电商 Demo —— 业务层 */
(function () {
  'use strict';

  var D = window.TMAP_DATA;
  var $ = function (id) { return document.getElementById(id); };

  var state = {
    cat: 'all',
    radius: 3000,
    sort: 'distance',
    selected: null,
    routeFor: null,
    cart: [],
    user: { x: D.USER_DEFAULT.x, y: D.USER_DEFAULT.y, label: D.USER_DEFAULT.label, source: 'demo' }
  };

  var map = null;

  // 兜底：脚本异常时给出可见提示，避免"白屏无声"
  window.addEventListener('error', function (e) {
    var el = document.getElementById('errbar');
    if (!el) return;
    var file = (e.filename || '').split('/').pop();
    el.textContent = '脚本错误：' + (e.message || '未知错误') + (file ? '（' + file + ':' + (e.lineno || 0) + '）' : '');
    el.style.display = 'block';
  });

  /* ---------------- 工具 ---------------- */
  function money(n) {
    return '¥' + (Math.round(n * 100) / 100).toFixed(n % 1 === 0 ? 0 : 1);
  }
  function fmtKm(m) {
    return m >= 1000 ? (m / 1000).toFixed(1) + ' km' : Math.round(m) + ' m';
  }
  function etaMin(m) {
    return Math.max(8, Math.round(12 + m / 260));
  }
  function parseCount(s) {
    if (!s || s === '—') return 0;
    var m = /([\d.]+)\s*(万|千)?/.exec(s);
    if (!m) return 0;
    var v = parseFloat(m[1]);
    if (m[2] === '万') v *= 10000;
    else if (m[2] === '千') v *= 1000;
    return v;
  }

  var toastTimer = 0;
  function toast(msg) {
    var el = $('toast');
    el.textContent = msg;
    el.classList.add('show');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(function () { el.classList.remove('show'); }, 2600);
  }

  /* ---------------- 数据处理 ---------------- */
  function prepare() {
    var list = D.STORES.map(function (s) {
      var copy = {};
      for (var k in s) copy[k] = s[k];
      copy.dist = D.dist(s, state.user);
      copy.eta = etaMin(copy.dist);
      copy.outside = copy.dist > state.radius;
      return copy;
    });
    list.sort(function (a, b) { return a.dist - b.dist; });
    return list;
  }

  var prepared = [];
  function current() {
    var out = prepared.filter(function (s) {
      if (s.outside) return false;
      if (state.cat !== 'all' && s.cat !== state.cat) return false;
      return true;
    });
    if (state.sort === 'rating') out.sort(function (a, b) { return parseFloat(b.rating) - parseFloat(a.rating) || a.dist - b.dist; });
    else if (state.sort === 'sales') out.sort(function (a, b) { return parseCount(b.orders) - parseCount(a.orders) || a.dist - b.dist; });
    else out.sort(function (a, b) { return a.dist - b.dist; });
    return out;
  }

  function getStore(id) {
    for (var i = 0; i < prepared.length; i++) if (prepared[i].id === id) return prepared[i];
    return null;
  }

  /* ---------------- 地图同步 ---------------- */
  function syncMap() {
    var list = current();
    var visible = prepared.map(function (s) {
      return {
        id: s.id, name: s.name, short: s.short, x: s.x, y: s.y,
        emoji: s.emoji, g: s.g, outside: s.outside,
        rank: list.indexOf(s) === -1 ? 999 : list.indexOf(s)
      };
    });
    map.setStores(visible);
    map.setRadius(state.radius);
    map.setUser(state.user);
  }

  /* ---------------- 分类 ---------------- */
  function renderChips() {
    var box = $('chips');
    box.innerHTML = '';
    D.CATEGORIES.forEach(function (c) {
      var inCat = prepared.filter(function (s) {
        return !s.outside && (c.id === 'all' || s.cat === c.id);
      }).length;
      var b = document.createElement('button');
      b.type = 'button';
      b.className = 'chip' + (state.cat === c.id ? ' on' : '');
      b.innerHTML = '<span class="chip-ico">' + c.icon + '</span>' + c.name +
        '<span class="chip-n">' + inCat + '</span>';
      b.addEventListener('click', function () {
        state.cat = c.id;
        renderChips();
        renderList();
        syncMap();
      });
      box.appendChild(b);
    });
  }

  /* ---------------- 半径 ---------------- */
  function renderRadius() {
    var box = $('radiusSwitch');
    var opts = [1000, 2000, 3000, 5000];
    box.innerHTML = '<span class="rs-label">配送圈</span>';
    opts.forEach(function (m) {
      var b = document.createElement('button');
      b.type = 'button';
      b.className = 'rs' + (state.radius === m ? ' on' : '');
      b.textContent = m / 1000 + 'km';
      b.addEventListener('click', function () {
        state.radius = m;
        renderRadius();
        prepared = prepare();
        renderChips();
        renderList();
        syncMap();
      });
      box.appendChild(b);
    });
  }

  /* ---------------- 列表 ---------------- */
  function renderList() {
    var list = current();
    $('listCount').textContent = list.length + ' 家';
    var outCount = prepared.filter(function (s) {
      return s.outside && (state.cat === 'all' || s.cat === state.cat);
    }).length;
    $('listHint').textContent = outCount > 0
      ? (state.radius / 1000) + 'km 外还有 ' + outCount + ' 家门店'
      : '当前范围内共 ' + list.length + ' 家门店';

    var box = $('storeList');
    box.innerHTML = '';
    if (!list.length) {
      box.innerHTML = '<div class="empty">这个分类下附近暂时没有门店<br><span>试试放大配送圈或切换分类</span></div>';
      return;
    }
    list.forEach(function (s) {
      var card = document.createElement('article');
      card.className = 'shop' + (state.selected === s.id ? ' on' : '');
      card.setAttribute('data-id', s.id);
      card.innerHTML =
        '<div class="thumb g' + s.g + '"><span>' + s.emoji + '</span><i class="cat">' + s.catName + '</i></div>' +
        '<div class="shop-main">' +
          '<h3 class="shop-name">' + s.name + '</h3>' +
          '<div class="shop-meta">' +
            '<b class="star">★ ' + s.rating + '</b>' +
            '<span>' + s.orders + '</span>' +
            '<span class="dot">·</span>' +
            '<span>' + fmtKm(s.dist) + '</span>' +
          '</div>' +
          '<div class="shop-tags">' +
            s.mode.slice(0, 2).map(function (m) { return '<i class="tag">' + m + '</i>'; }).join('') +
            '<i class="tag hot">预计 ' + s.eta + ' 分钟</i>' +
          '</div>' +
          '<div class="shop-foot"><span class="promo">' + s.promo + '</span>' +
            '<button type="button" class="btn-nav" data-nav="' + s.id + '">导航</button></div>' +
        '</div>';
      card.addEventListener('click', function (ev) {
        if (ev.target.closest('[data-nav]')) return;
        select(s.id, true);
      });
      box.appendChild(card);
    });

    box.querySelectorAll('[data-nav]').forEach(function (b) {
      b.addEventListener('click', function (ev) {
        ev.stopPropagation();
        startRoute(b.getAttribute('data-nav'));
      });
    });
  }

  /* ---------------- 详情 ---------------- */
  function renderDetail() {
    var s = state.selected ? getStore(state.selected) : null;
    var panel = $('detail');
    if (!s) {
      panel.classList.remove('open');
      return;
    }
    var route = state.routeFor === s.id ? map.getRoute() : null;

    var stepsHtml = '';
    if (route) {
      stepsHtml =
        '<div class="route-card">' +
          '<div class="rc-head"><div><b>路线导航</b><span>' + fmtKm(route.dist) + ' · 骑行约 ' +
            Math.max(3, Math.round(route.dist / 250)) + ' 分钟</span></div>' +
            '<button type="button" class="link" id="btnEndRoute">结束</button></div>' +
          '<ol class="steps">' +
            route.steps.map(function (st) {
              return '<li><i>' + st.icon + '</i><span>' + st.t + '</span>' +
                (st.d ? '<em>' + st.d + '</em>' : '') + '</li>';
            }).join('') +
          '</ol>' +
        '</div>';
    }

    var prods = s.products.map(function (p, i) {
      return '<div class="prod">' +
        '<div class="pthumb g' + ((s.g + i) % 6 + 1) + '"><span>' + p.e + '</span></div>' +
        '<div class="pinfo">' +
          '<p class="pname">' + p.n + '</p>' +
          '<p class="pmeta"><b>' + money(p.p) + '</b><s>' + money(p.o) + '</s><span>已售 ' + p.s + '</span></p>' +
        '</div>' +
        '<button type="button" class="btn-add" data-add="' + i + '">＋</button>' +
      '</div>';
    }).join('');

    $('detailBody').innerHTML =
      '<div class="d-topbar">' +
        '<button type="button" class="d-back" id="btnBack">←</button>' +
        '<b>门店详情</b>' +
        '<span class="d-tag">' + s.catName + '</span>' +
      '</div>' +
      '<div class="d-hero g' + s.g + '">' +
        '<span class="d-emoji">' + s.emoji + '</span>' +
        '<div class="d-hero-txt"><h2>' + s.name + '</h2>' +
          '<p>★ ' + s.rating + ' · ' + s.reviews + ' 条评价 · ' + s.catName + '</p></div>' +
      '</div>' +
      '<div class="d-body">' +
        '<p class="d-addr"><i>📍</i>' + s.addr + '</p>' +
        '<div class="d-stats">' +
          '<div><b>' + fmtKm(s.dist) + '</b><span>距离</span></div>' +
          '<div><b>' + s.eta + '′</b><span>预计送达</span></div>' +
          '<div><b>' + s.hours.split(' - ')[1] + '</b><span>今日打烊</span></div>' +
        '</div>' +
        '<div class="d-actions">' +
          '<button type="button" class="btn-primary" id="btnGo">' +
            (route ? '重新规划' : '导航到这里') + '</button>' +
          '<button type="button" class="btn-ghost" id="btnPickup">到店自提</button>' +
        '</div>' +
        stepsHtml +
        '<div class="d-promo">🎟️ ' + s.promo + '</div>' +
        '<p class="d-desc">' + s.desc + '</p>' +
        '<h4 class="d-sub">门店在售 · ' + s.products.length + ' 件</h4>' +
        '<div class="prods">' + prods + '</div>' +
        '<p class="d-foot">坐标 ' + s.lat.toFixed(4) + ', ' + s.lng.toFixed(4) + ' · 营业 ' + s.hours + '</p>' +
      '</div>';

    panel.classList.add('open');

    $('btnBack').addEventListener('click', function () { deselect(); });
    $('btnGo').addEventListener('click', function () { startRoute(s.id); });
    $('btnPickup').addEventListener('click', function () {
      toast('已为你预约自提，凭手机号到「' + s.short + '」前台取货');
    });
    var end = $('btnEndRoute');
    if (end) end.addEventListener('click', function () { stopRoute(); });

    $('detailBody').querySelectorAll('[data-add]').forEach(function (b) {
      b.addEventListener('click', function () {
        var p = s.products[parseInt(b.getAttribute('data-add'), 10)];
        addToCart(s, p);
      });
    });
  }

  /* ---------------- 选择 / 导航 ---------------- */
  function select(id, fly) {
    var s = getStore(id);
    if (!s) return;
    state.selected = id;
    if (state.routeFor && state.routeFor !== id) stopRoute(true);
    map.setSelected(id);
    if (fly) map.focus(s.x, s.y, Math.max(map.getZoom(), 0.2));
    renderList();
    renderDetail();
  }

  function deselect() {
    state.selected = null;
    state.routeFor = null;
    map.clearRoute();
    map.setSelected(null);
    $('detail').classList.remove('open');
    renderList();
    syncMap();
  }

  function startRoute(id) {
    var s = getStore(id);
    if (!s) return;
    state.selected = id;
    state.routeFor = id;
    map.setSelected(id);
    map.showRoute(s);
    map.focus((s.x + state.user.x) / 2, (s.y + state.user.y) / 2, Math.max(map.getZoom(), 0.14));
    renderList();
    renderDetail();
    var r = map.getRoute();
    toast('已规划路线：' + fmtKm(r.dist) + '，骑行约 ' + Math.max(3, Math.round(r.dist / 250)) + ' 分钟');
  }

  function stopRoute(silent) {
    state.routeFor = null;
    map.clearRoute();
    renderDetail();
    if (!silent) toast('已结束导航');
  }

  /* ---------------- 购物车 ---------------- */
  function addToCart(store, product) {
    var key = store.id + '::' + product.n;
    var found = null;
    for (var i = 0; i < state.cart.length; i++) {
      if (state.cart[i].key === key) { found = state.cart[i]; break; }
    }
    if (found) found.qty += 1;
    else state.cart.push({ key: key, id: store.id, shop: store.short, name: product.n, price: product.p, emoji: product.e, g: store.g, qty: 1 });
    renderCart();
    toast('已加入购物车 · ' + product.n);
  }

  function cartTotal() {
    return state.cart.reduce(function (a, b) { return a + b.price * b.qty; }, 0);
  }
  function cartCount() {
    return state.cart.reduce(function (a, b) { return a + b.qty; }, 0);
  }

  function renderCart() {
    var c = cartCount();
    var badge = $('cartCount');
    badge.textContent = c;
    badge.classList.toggle('zero', c === 0);

    var bar = $('cartBar');
    bar.classList.toggle('show', c > 0);
    var sum = money(cartTotal());
    $('cartBarCount').textContent = c;
    $('cartBarTotal').textContent = sum;
    $('cartSum').textContent = sum;
    $('cartBarTotal2').textContent = sum;

    var box = $('cartItems');
    if (!state.cart.length) {
      box.innerHTML = '<div class="empty">购物车还是空的<br><span>在地图上找家店逛逛吧</span></div>';
      return;
    }
    box.innerHTML = state.cart.map(function (it, i) {
      return '<div class="citem">' +
        '<div class="cthumb g' + it.g + '"><span>' + it.emoji + '</span></div>' +
        '<div class="cinfo"><p>' + it.name + '</p><span>' + it.shop + '</span></div>' +
        '<div class="cright"><b>' + money(it.price * it.qty) + '</b>' +
          '<div class="qty"><button type="button" data-dec="' + i + '">−</button>' +
          '<span>' + it.qty + '</span><button type="button" data-inc="' + i + '">＋</button></div>' +
        '</div></div>';
    }).join('');

    box.querySelectorAll('[data-inc]').forEach(function (b) {
      b.addEventListener('click', function () {
        state.cart[parseInt(b.getAttribute('data-inc'), 10)].qty += 1;
        renderCart();
      });
    });
    box.querySelectorAll('[data-dec]').forEach(function (b) {
      b.addEventListener('click', function () {
        var i = parseInt(b.getAttribute('data-dec'), 10);
        state.cart[i].qty -= 1;
        if (state.cart[i].qty <= 0) state.cart.splice(i, 1);
        renderCart();
      });
    });
  }

  /* ---------------- 定位 ---------------- */
  function locate() {
    if (!navigator.geolocation) { toast('当前浏览器不支持定位'); return; }
    toast('正在获取你的位置…');
    navigator.geolocation.getCurrentPosition(function (pos) {
      var w = D.toWorld(pos.coords.latitude, pos.coords.longitude);
      if (Math.hypot(w.x, w.y) > 60000) {
        toast('你不在演示城市（杭州），已保留演示定位点');
        return;
      }
      setUser({ x: w.x, y: w.y, label: '我的位置', source: 'gps' }, true);
      toast('定位成功 · 已按你的位置重算距离与配送时效');
    }, function (err) {
      var m = err && err.code === 1 ? '定位权限被拒绝' : '定位超时';
      toast(m + '，已使用演示位置');
    }, { enableHighAccuracy: true, timeout: 8000, maximumAge: 30000 });
  }

  function setUser(u, fly) {
    state.user = u;
    prepared = prepare();
    if (state.selected) {
      var sel = getStore(state.selected);
      if (!sel || sel.outside) {
        state.selected = null;
        state.routeFor = null;
        map.clearRoute();
        map.setSelected(null);
        $('detail').classList.remove('open');
      }
    }
    syncMap();
    renderChips();
    renderList();
    if (state.routeFor) {
      var s = getStore(state.routeFor);
      if (s) { map.showRoute(s); renderDetail(); }
    }
    if (fly) map.focus(u.x, u.y, Math.max(map.getZoom(), 0.15));
    $('userLabel').textContent = u.label;
  }

  /* ---------------- 搜索 ---------------- */
  function setupSearch() {
    var input = $('searchInput');
    var box = $('suggest');
    var items = [];

    D.STORES.forEach(function (s) {
      items.push({ label: s.name, sub: '门店 · ' + s.catName, x: s.x, y: s.y, id: s.id, type: 'store' });
      s.products.forEach(function (p) {
        items.push({ label: p.n, sub: '商品 · ' + s.short, x: s.x, y: s.y, id: s.id, type: 'product' });
      });
    });
    D.POIS.forEach(function (p) {
      items.push({ label: p.n, sub: '地点', x: p.x, y: p.y, type: 'poi' });
    });

    function close() { box.classList.remove('open'); }

    input.addEventListener('input', function () {
      var q = input.value.trim();
      if (!q) { close(); return; }
      var hits = items.filter(function (it) { return it.label.indexOf(q) !== -1; }).slice(0, 7);
      if (!hits.length) {
        box.innerHTML = '<div class="sg-empty">没有找到「' + q + '」</div>';
        box.classList.add('open');
        return;
      }
      box.innerHTML = hits.map(function (h, i) {
        return '<button type="button" class="sg" data-i="' + i + '">' +
          '<i>' + (h.type === 'poi' ? '🗺️' : h.type === 'store' ? '🏪' : '📦') + '</i>' +
          '<span><b>' + h.label + '</b><em>' + h.sub + '</em></span></button>';
      }).join('');
      box.classList.add('open');
      box.querySelectorAll('.sg').forEach(function (b) {
        b.addEventListener('click', function () {
          var h = hits[parseInt(b.getAttribute('data-i'), 10)];
          input.value = h.label;
          close();
          if (h.id) select(h.id, true);
          else { map.focus(h.x, h.y, 0.22); toast('已定位到「' + h.label + '」'); }
        });
      });
    });

    input.addEventListener('keydown', function (e) {
      if (e.key === 'Enter') {
        var first = box.querySelector('.sg');
        if (first) first.click();
      }
      if (e.key === 'Escape') { input.value = ''; close(); input.blur(); }
    });

    function pickFirst() {
      var first = box.querySelector('.sg');
      if (first) { first.click(); return; }
      var q = input.value.trim();
      if (!q) { input.focus(); return; }
      var hit = items.filter(function (it) { return it.label.indexOf(q) !== -1; })[0];
      if (!hit) { toast('没有找到「' + q + '」'); return; }
      input.value = hit.label;
      close();
      if (hit.id) select(hit.id, true);
      else { map.focus(hit.x, hit.y, 0.22); toast('已定位到「' + hit.label + '」'); }
    }
    $('searchGo').addEventListener('click', pickFirst);

    document.addEventListener('click', function (e) {
      if (!e.target.closest('.search')) close();
    });
  }

  /* ---------------- 比例尺 ---------------- */
  function updateScale(z) {
    var target = 110;
    var mPer100 = 100 / z;
    var candidates = [20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000];
    var best = candidates[0];
    for (var i = 0; i < candidates.length; i++) {
      if (candidates[i] * z <= target) best = candidates[i];
    }
    var px = Math.max(24, best * z);
    $('scaleLine').style.width = px + 'px';
    $('scaleText').textContent = best >= 1000 ? best / 1000 + ' km' : best + ' m';
  }

  /* ---------------- 启动 ---------------- */
  function boot() {
    prepared = prepare();

    map = TMap.create({
      canvas: $('map'),
      overlay: $('markers'),
      user: state.user,
      center: { x: 950, y: 120 },
      on: {
        marker: function (id) { select(id, true); },
        click: function () {
          if (state.selected) deselect();
        },
        view: function (v) { updateScale(v.zoom); }
      }
    });

    syncMap();
    renderChips();
    renderRadius();
    renderList();
    renderDetail();
    renderCart();
    setupSearch();
    $('userLabel').textContent = state.user.label;

    $('mapZoomIn').addEventListener('click', function () { map.zoomBy(1.35); });
    $('mapZoomOut').addEventListener('click', function () { map.zoomBy(1 / 1.35); });
    $('btnRecenter').addEventListener('click', function () {
      map.focus(state.user.x, state.user.y, 0.16);
    });
    $('btnLocate').addEventListener('click', locate);
    $('btnReset').addEventListener('click', function () { map.reset(); });

    $('sortTabs').querySelectorAll('button').forEach(function (b) {
      b.addEventListener('click', function () {
        state.sort = b.getAttribute('data-sort');
        $('sortTabs').querySelectorAll('button').forEach(function (x) { x.classList.toggle('on', x === b); });
        renderList();
        syncMap();
      });
    });

    $('btnCart').addEventListener('click', function () { $('cartDrawer').classList.add('open'); });
    $('btnCartClose').addEventListener('click', function () { $('cartDrawer').classList.remove('open'); });
    $('cartBar').addEventListener('click', function () { $('cartDrawer').classList.add('open'); });
    $('btnCheckout').addEventListener('click', function (e) {
      e.stopPropagation();
      toast('演示环境：结算需接入真实交易与支付链路');
    });

    document.addEventListener('keydown', function (e) {
      if (e.key === 'Escape') {
        $('cartDrawer').classList.remove('open');
        if (state.routeFor) stopRoute(true);
        else if (state.selected) deselect();
      }
    });

    document.querySelectorAll('.navlink').forEach(function (a) {
      a.addEventListener('click', function (e) {
        e.preventDefault();
        if (a.classList.contains('on')) return;
        toast('演示版聚焦「地图逛逛」，其他频道暂未开放');
      });
    });

    setTimeout(function () { $('hint').classList.add('fade'); }, 5200);
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', boot);
  else boot();
})();
