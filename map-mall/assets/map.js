/* 淘街 · 地图电商 Demo —— 矢量地图引擎
 * 纯 Canvas 自绘：路网 / 水系 / 绿地 / 地铁 / POI / 半径圈 / 导航路线
 * 无外部依赖、无 API Key、离线可用
 */
window.TMap = (function () {
  'use strict';

  var D = window.TMAP_DATA;
  var MIN_Z = 0.03;
  var MAX_Z = 0.62;

  function clamp(v, a, b) { return Math.max(a, Math.min(b, v)); }
  function lerp(a, b, t) { return a + (b - a) * t; }

  function create(opts) {
    var canvas = opts.canvas;
    var ctx = canvas.getContext('2d');
    var overlay = opts.overlay;
    var on = opts.on || {};

    var S = {
      W: 1, H: 1, dpr: 1,
      cam: { x: (opts.center && opts.center.x) || 950, y: (opts.center && opts.center.y) || 120, z: 0.088 },
      stores: [],
      selected: null,
      user: opts.user || { x: 2210, y: 550 },
      radius: 3000,
      route: null,
      marks: {},
      meEl: null,
      dirty: true,
      flyRaf: 0,
      pointers: {},
      pinch: null,
      drag: null
    };

    /* ---------- 坐标换算 ---------- */
    function sx(wx) { return (wx - S.cam.x) * S.cam.z + S.W / 2; }
    function sy(wy) { return S.H / 2 - (wy - S.cam.y) * S.cam.z; }
    function toWorld(px, py) {
      return { x: S.cam.x + (px - S.W / 2) / S.cam.z, y: S.cam.y - (py - S.H / 2) / S.cam.z };
    }

    /* ---------- 尺寸 ---------- */
    function resize() {
      var r = canvas.getBoundingClientRect();
      S.W = Math.max(1, Math.round(r.width));
      S.H = Math.max(1, Math.round(r.height));
      S.dpr = Math.min(window.devicePixelRatio || 1, 2);
      canvas.width = Math.round(S.W * S.dpr);
      canvas.height = Math.round(S.H * S.dpr);
      S.dirty = true;
    }

    /* ---------- 绘制 ---------- */
    function polyPath(pts) {
      ctx.beginPath();
      for (var i = 0; i < pts.length; i++) {
        var x = sx(pts[i][0]), y = sy(pts[i][1]);
        if (i === 0) ctx.moveTo(x, y); else ctx.lineTo(x, y);
      }
    }

    function drawBase() {
      var M = D.MAP;
      ctx.fillStyle = M.bg;
      ctx.fillRect(0, 0, S.W, S.H);

      // 绿地（陆地）
      ctx.fillStyle = M.park;
      var p, pk;
      for (p = 0; p < D.PARKS.length; p++) {
        pk = D.PARKS[p];
        if (pk.island) continue;
        polyPath(pk.pts);
        ctx.closePath();
        ctx.fill();
      }

      // 水系
      for (var r = 0; r < D.RIVERS.length; r++) {
        var rv = D.RIVERS[r];
        polyPath(rv.pts);
        ctx.lineWidth = Math.max(1.5, rv.w * S.cam.z);
        ctx.strokeStyle = M.water;
        ctx.lineCap = 'round';
        ctx.lineJoin = 'round';
        ctx.stroke();
      }

      polyPath(D.LAKE);
      ctx.closePath();
      ctx.fillStyle = M.water;
      ctx.fill();
      ctx.lineWidth = 1;
      ctx.strokeStyle = M.waterEdge;
      ctx.stroke();

      // 湖中岛屿 / 半岛
      ctx.fillStyle = M.park;
      for (p = 0; p < D.PARKS.length; p++) {
        pk = D.PARKS[p];
        if (!pk.island) continue;
        polyPath(pk.pts);
        ctx.closePath();
        ctx.fill();
      }
    }

    function drawRoads(kind, fill, casing, minW) {
      var z = S.cam.z;
      var i, rd;
      // 底描边
      for (i = 0; i < D.ROADS.length; i++) {
        rd = D.ROADS[i];
        if (rd.kind !== kind) continue;
        polyPath(rd.pts);
        ctx.lineWidth = Math.max(minW, rd.w * z) + 2.4;
        ctx.strokeStyle = casing;
        ctx.lineCap = 'round';
        ctx.lineJoin = 'round';
        ctx.stroke();
      }
      // 路面
      for (i = 0; i < D.ROADS.length; i++) {
        rd = D.ROADS[i];
        if (rd.kind !== kind) continue;
        polyPath(rd.pts);
        ctx.lineWidth = Math.max(minW, rd.w * z);
        ctx.strokeStyle = fill;
        ctx.stroke();
      }
    }

    function drawMetro() {
      var z = S.cam.z;
      ctx.lineCap = 'round';
      ctx.lineJoin = 'round';
      for (var m = 0; m < D.METRO.length; m++) {
        var line = D.METRO[m];
        ctx.globalAlpha = 0.85;
        polyPath(line.pts);
        ctx.lineWidth = 2.2;
        ctx.strokeStyle = line.color;
        ctx.stroke();

        for (var s = 0; s < line.stations.length; s++) {
          var pt = line.pts[line.stations[s]];
          var x = sx(pt[0]), y = sy(pt[1]);
          ctx.globalAlpha = 1;
          ctx.beginPath();
          ctx.arc(x, y, 3.1, 0, Math.PI * 2);
          ctx.fillStyle = '#fff';
          ctx.fill();
          ctx.lineWidth = 1.6;
          ctx.strokeStyle = line.color;
          ctx.stroke();
        }
        ctx.globalAlpha = 1;
      }
    }

    function drawText(txt, x, y, size, color, weight, halo) {
      ctx.font = (weight || 600) + ' ' + size + 'px "PingFang SC","Microsoft YaHei",system-ui,sans-serif';
      ctx.textAlign = 'center';
      ctx.textBaseline = 'middle';
      if (halo !== false) {
        ctx.lineWidth = 3.2;
        ctx.strokeStyle = 'rgba(255,255,255,.92)';
        ctx.strokeText(txt, x, y);
      }
      ctx.fillStyle = color;
      ctx.fillText(txt, x, y);
    }

    function drawRoadLabels() {
      var z = S.cam.z;
      if (z < 0.062) return;
      var M = D.MAP;
      var done = {};
      for (var i = 0; i < D.ROADS.length; i++) {
        var rd = D.ROADS[i];
        if (!rd.name || done[rd.name]) continue;
        if (rd.kind !== 'major') continue;
        // 取最长段中点
        var best = -1, bi = 0;
        for (var s = 0; s < rd.pts.length - 1; s++) {
          var dx = rd.pts[s + 1][0] - rd.pts[s][0];
          var dy = rd.pts[s + 1][1] - rd.pts[s][1];
          var len = Math.hypot(dx, dy);
          if (len > best) { best = len; bi = s; }
        }
        var a = rd.pts[bi], b = rd.pts[bi + 1];
        var mx = (a[0] + b[0]) / 2, my = (a[1] + b[1]) / 2;
        var px = sx(mx), py = sy(my);
        if (px < -40 || px > S.W + 40 || py < -20 || py > S.H + 20) continue;
        var ang = Math.atan2(-(b[1] - a[1]), b[0] - a[0]);
        if (ang > Math.PI / 2) ang -= Math.PI;
        if (ang < -Math.PI / 2) ang += Math.PI;
        ctx.save();
        ctx.translate(px, py);
        ctx.rotate(ang);
        drawText(rd.name, 0, 0, 10, M.label, 500);
        ctx.restore();
        done[rd.name] = true;
      }
    }

    function drawPois() {
      var z = S.cam.z;
      for (var i = 0; i < D.POIS.length; i++) {
        var p = D.POIS[i];
        if (p.tier === 2 && z < 0.075) continue;
        var x = sx(p.x), y = sy(p.y);
        if (x < -60 || x > S.W + 60 || y < -20 || y > S.H + 20) continue;
        drawText(p.n, x, y, p.size, D.MAP.labelStrong, 700);
      }
    }

    function drawRadius() {
      if (!S.radius || S.radius <= 0) return;
      var x = sx(S.user.x), y = sy(S.user.y);
      var rr = S.radius * S.cam.z;
      if (rr < 6) return;
      ctx.beginPath();
      ctx.arc(x, y, rr, 0, Math.PI * 2);
      ctx.fillStyle = 'rgba(255,80,0,.045)';
      ctx.fill();
      ctx.setLineDash([6, 6]);
      ctx.lineWidth = 1.4;
      ctx.strokeStyle = 'rgba(255,80,0,.42)';
      ctx.stroke();
      ctx.setLineDash([]);

      var lab = (S.radius / 1000).toFixed(S.radius % 1000 === 0 ? 0 : 1) + ' km 配送圈';
      drawText(lab, x, y - rr - 12, 11, 'rgba(214,74,0,.9)', 700);
    }

    function drawRoute() {
      var rt = S.route;
      if (!rt || !rt.pts || rt.pts.length < 2) return;
      // 外描边
      polyPath(rt.pts);
      ctx.lineCap = 'round';
      ctx.lineJoin = 'round';
      ctx.lineWidth = 9;
      ctx.strokeStyle = 'rgba(255,255,255,.95)';
      ctx.stroke();
      // 主色
      polyPath(rt.pts);
      ctx.lineWidth = 5;
      ctx.strokeStyle = '#ff5000';
      ctx.stroke();
      // 流动虚线
      polyPath(rt.pts);
      ctx.lineWidth = 2;
      ctx.strokeStyle = 'rgba(255,255,255,.85)';
      ctx.setLineDash([2, 12]);
      ctx.stroke();
      ctx.setLineDash([]);

      // 转弯点
      for (var i = 1; i < rt.pts.length - 1; i++) {
        var x = sx(rt.pts[i][0]), y = sy(rt.pts[i][1]);
        ctx.beginPath();
        ctx.arc(x, y, 4, 0, Math.PI * 2);
        ctx.fillStyle = '#fff';
        ctx.fill();
        ctx.lineWidth = 2;
        ctx.strokeStyle = '#ff5000';
        ctx.stroke();
      }

      // 终点旗
      var last = rt.pts[rt.pts.length - 1];
      var ex = sx(last[0]), ey = sy(last[1]);
      ctx.beginPath();
      ctx.arc(ex, ey, 6, 0, Math.PI * 2);
      ctx.fillStyle = '#ff5000';
      ctx.fill();
      ctx.lineWidth = 2.5;
      ctx.strokeStyle = '#fff';
      ctx.stroke();
    }

    function draw() {
      var dpr = S.dpr;
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      ctx.clearRect(0, 0, S.W, S.H);

      drawBase();
      drawRoads('minor', D.MAP.minorFill, D.MAP.minorCase, 1.2);
      drawRoads('major', D.MAP.majorFill, D.MAP.majorCase, 2.2);
      drawRoads('highway', D.MAP.hwFill, D.MAP.hwCase, 2);
      drawMetro();
      drawRoadLabels();
      drawPois();
      drawRadius();
      drawRoute();
    }

    /* ---------- 图钉 ---------- */
    function ensureMarker(store) {
      var el = S.marks[store.id];
      if (el) return el;
      el = document.createElement('button');
      el.className = 'mk';
      el.type = 'button';
      el.setAttribute('data-id', store.id);
      el.setAttribute('aria-label', store.name);
      el.innerHTML =
        '<span class="mk-pin" data-g="' + (store.g || 1) + '">' +
        '<span class="mk-ico">' + (store.emoji || '🛍️') + '</span>' +
        '<span class="mk-badge"></span>' +
        '</span>' +
        '<span class="mk-tip">' + store.short + '</span>';
      el.addEventListener('click', function (ev) {
        ev.stopPropagation();
        if (on.marker) on.marker(store.id);
      });
      overlay.appendChild(el);
      S.marks[store.id] = el;
      return el;
    }

    function layout() {
      var placed = [];
      var list = S.stores.slice().sort(function (a, b) {
        if (a.id === S.selected) return -1;
        if (b.id === S.selected) return 1;
        return (a.rank || 0) - (b.rank || 0);
      });

      for (var i = 0; i < list.length; i++) {
        var st = list[i];
        var el = ensureMarker(st);
        var x = sx(st.x), y = sy(st.y);
        if (x < -80 || x > S.W + 80 || y < -80 || y > S.H + 80) {
          el.style.display = 'none';
          continue;
        }
        var isSel = st.id === S.selected;
        var far = st.outside;
        var blocked = false;
        if (!isSel) {
          for (var k = 0; k < placed.length; k++) {
            if (Math.abs(placed[k][0] - x) < 34 && Math.abs(placed[k][1] - y) < 40) { blocked = true; break; }
          }
        }
        if (blocked) { el.style.display = 'none'; continue; }
        placed.push([x, y]);
        el.style.display = 'block';
        el.style.transform = 'translate3d(' + (x - 20) + 'px,' + (y - 44) + 'px,0)';
        el.classList.toggle('is-sel', isSel);
        el.classList.toggle('is-out', !!far);
      }

      // 我的位置
      if (!S.meEl) {
        S.meEl = document.createElement('div');
        S.meEl.className = 'me';
        S.meEl.innerHTML = '<span class="me-ring"></span><span class="me-dot"></span>';
        overlay.appendChild(S.meEl);
      }
      var mx = sx(S.user.x), my = sy(S.user.y);
      S.meEl.style.transform = 'translate3d(' + (mx - 12) + 'px,' + (my - 12) + 'px,0)';

      if (on.view) on.view({ zoom: S.cam.z });
    }

    /* ---------- 主循环 ---------- */
    function loop() {
      if (S.dirty) {
        S.dirty = false;
        draw();
        layout();
      }
      requestAnimationFrame(loop);
    }

    /* ---------- 交互 ---------- */
    function zoomAt(px, py, nz) {
      nz = clamp(nz, MIN_Z, MAX_Z);
      var w = toWorld(px, py);
      S.cam.z = nz;
      S.cam.x = w.x - (px - S.W / 2) / nz;
      S.cam.y = w.y + (py - S.H / 2) / nz;
      S.dirty = true;
    }

    function cancelFly() {
      if (S.flyRaf) { cancelAnimationFrame(S.flyRaf); S.flyRaf = 0; }
    }

    function flyTo(x, y, z, ms) {
      cancelFly();
      var from = { x: S.cam.x, y: S.cam.y, z: S.cam.z };
      var to = { x: x, y: y, z: clamp(z == null ? S.cam.z : z, MIN_Z, MAX_Z) };
      var dur = ms == null ? 620 : ms;
      var t0 = performance.now();
      function step(t) {
        var p = Math.min(1, (t - t0) / dur);
        var e = p < 0.5 ? 2 * p * p : 1 - Math.pow(-2 * p + 2, 2) / 2;
        S.cam.x = lerp(from.x, to.x, e);
        S.cam.y = lerp(from.y, to.y, e);
        S.cam.z = lerp(from.z, to.z, e);
        S.dirty = true;
        if (p < 1) S.flyRaf = requestAnimationFrame(step);
        else S.flyRaf = 0;
      }
      S.flyRaf = requestAnimationFrame(step);
    }

    canvas.addEventListener('wheel', function (e) {
      e.preventDefault();
      cancelFly();
      var r = canvas.getBoundingClientRect();
      var factor = Math.exp(-e.deltaY * 0.0016);
      zoomAt(e.clientX - r.left, e.clientY - r.top, S.cam.z * factor);
    }, { passive: false });

    canvas.addEventListener('pointerdown', function (e) {
      cancelFly();
      canvas.setPointerCapture(e.pointerId);
      S.pointers[e.pointerId] = { x: e.clientX, y: e.clientY };
      var ids = Object.keys(S.pointers);
      if (ids.length === 1) {
        S.drag = { px: e.clientX, py: e.clientY, moved: false };
      } else if (ids.length === 2) {
        var a = S.pointers[ids[0]], b = S.pointers[ids[1]];
        S.pinch = {
          d: Math.hypot(a.x - b.x, a.y - b.y),
          mx: (a.x + b.x) / 2, my: (a.y + b.y) / 2,
          cam: { x: S.cam.x, y: S.cam.y, z: S.cam.z }
        };
        S.drag = null;
      }
    });

    canvas.addEventListener('pointermove', function (e) {
      if (!S.pointers[e.pointerId]) return;
      S.pointers[e.pointerId] = { x: e.clientX, y: e.clientY };
      var ids = Object.keys(S.pointers);

      if (ids.length >= 2 && S.pinch) {
        var a = S.pointers[ids[0]], b = S.pointers[ids[1]];
        var d = Math.hypot(a.x - b.x, a.y - b.y);
        if (d < 10) return;
        var mx = (a.x + b.x) / 2, my = (a.y + b.y) / 2;
        var k = d / S.pinch.d;
        var nz = clamp(S.pinch.cam.z * k, MIN_Z, MAX_Z);
        var r = canvas.getBoundingClientRect();
        var sxp = S.pinch.mx - r.left, syp = S.pinch.my - r.top;
        var wx = S.pinch.cam.x + (sxp - S.W / 2) / S.pinch.cam.z;
        var wy = S.pinch.cam.y - (syp - S.H / 2) / S.pinch.cam.z;
        S.cam.z = nz;
        S.cam.x = wx - (mx - r.left - S.W / 2) / nz;
        S.cam.y = wy + (my - r.top - S.H / 2) / nz;
        S.dirty = true;
        return;
      }

      if (S.drag) {
        var dx = e.clientX - S.drag.px;
        var dy = e.clientY - S.drag.py;
        if (!S.drag.moved && Math.hypot(dx, dy) < 4) return;
        S.drag.moved = true;
        canvas.classList.add('grabbing');
        S.cam.x -= dx / S.cam.z;
        S.cam.y += dy / S.cam.z;
        S.drag.px = e.clientX;
        S.drag.py = e.clientY;
        S.dirty = true;
      }
    });

    function endPointer(e) {
      var wasDrag = S.drag;
      delete S.pointers[e.pointerId];
      if (Object.keys(S.pointers).length < 2) S.pinch = null;
      if (Object.keys(S.pointers).length === 0) {
        S.drag = null;
        canvas.classList.remove('grabbing');
        if (wasDrag && !wasDrag.moved && on.click) {
          var r = canvas.getBoundingClientRect();
          on.click(toWorld(e.clientX - r.left, e.clientY - r.top));
        }
      }
    }
    canvas.addEventListener('pointerup', endPointer);
    canvas.addEventListener('pointercancel', function (e) {
      delete S.pointers[e.pointerId];
      if (Object.keys(S.pointers).length === 0) { S.drag = null; S.pinch = null; }
    });

    canvas.addEventListener('dblclick', function (e) {
      var r = canvas.getBoundingClientRect();
      zoomAt(e.clientX - r.left, e.clientY - r.top, S.cam.z * 1.7);
    });

    /* ---------- 路线 ---------- */
    function pointSegDist(px, py, ax, ay, bx, by) {
      var dx = bx - ax, dy = by - ay;
      var l2 = dx * dx + dy * dy;
      var t = l2 ? ((px - ax) * dx + (py - ay) * dy) / l2 : 0;
      t = clamp(t, 0, 1);
      return Math.hypot(px - (ax + t * dx), py - (ay + t * dy));
    }

    function nearestRoad(x, y) {
      var best = null, bd = Infinity;
      for (var i = 0; i < D.ROADS.length; i++) {
        var rd = D.ROADS[i];
        if (!rd.name) continue;
        for (var s = 0; s < rd.pts.length - 1; s++) {
          var a = rd.pts[s], b = rd.pts[s + 1];
          var d = pointSegDist(x, y, a[0], a[1], b[0], b[1]);
          if (d < bd) { bd = d; best = rd.name; }
        }
      }
      return best;
    }

    function fmtDist(m) {
      return m >= 1000 ? (m / 1000).toFixed(1) + ' 公里' : Math.round(m / 10) * 10 + ' 米';
    }

    function buildRoute(to, storeName) {
      var a = { x: S.user.x, y: S.user.y };
      var b = { x: to.x, y: to.y };
      // L 形路径，贴合方格路网；若南北向路段会穿过湖面，则沿湖东侧绕行
      var legX = b.x;
      var y0 = Math.min(a.y, b.y), y1 = Math.max(a.y, b.y);
      for (var yy = y0; yy <= y1; yy += 80) {
        if (D.inPoly(legX, yy, D.LAKE)) { legX = 840; break; }
      }
      var pts = legX === b.x
        ? [[a.x, a.y], [b.x, a.y], [b.x, b.y]]
        : [[a.x, a.y], [legX, a.y], [legX, b.y], [b.x, b.y]];
      var total = 0;
      for (var i = 0; i < pts.length - 1; i++) {
        total += Math.hypot(pts[i + 1][0] - pts[i][0], pts[i + 1][1] - pts[i][1]);
      }

      var segs = [];
      for (var s = 0; s < pts.length - 1; s++) {
        var p0 = pts[s], p1 = pts[s + 1];
        var len = Math.hypot(p1[0] - p0[0], p1[1] - p0[1]);
        if (len < 15) continue;
        var mx = (p0[0] + p1[0]) / 2, my = (p0[1] + p1[1]) / 2;
        var dx = p1[0] - p0[0], dy = p1[1] - p0[1];
        var dir = Math.abs(dx) > Math.abs(dy) ? (dx > 0 ? '向东' : '向西') : (dy > 0 ? '向北' : '向南');
        segs.push({ road: nearestRoad(mx, my) || '城市道路', dir: dir, len: len });
      }

      var steps = [];
      steps.push({ t: '从「' + (S.user.label || '当前位置') + '」出发', d: '', icon: '📍' });
      for (var k = 0; k < segs.length; k++) {
        var sg = segs[k];
        steps.push({
          t: '沿' + sg.road + sg.dir + '行进',
          d: fmtDist(sg.len),
          icon: k === segs.length - 1 ? '↗️' : '🚦'
        });
      }
      steps.push({ t: '到达「' + storeName + '」', d: '全程 ' + fmtDist(total), icon: '🏁' });

      return { pts: pts, dist: total, steps: steps, to: b };
    }

    /* ---------- 对外 API ---------- */
    var api = {
      setStores: function (list) {
        S.stores = list;
        S.dirty = true;
      },
      setSelected: function (id) {
        S.selected = id;
        S.dirty = true;
      },
      setUser: function (u) {
        S.user = u;
        S.dirty = true;
      },
      setRadius: function (m) {
        S.radius = m;
        S.dirty = true;
      },
      zoomBy: function (k) {
        zoomAt(S.W / 2, S.H / 2, S.cam.z * k);
      },
      flyTo: flyTo,
      focus: function (x, y, z, ms) {
        if (z == null) z = Math.max(S.cam.z, 0.19);
        flyTo(x, y, z, ms);
      },
      showRoute: function (store) {
        S.route = buildRoute(store, store.name);
        S.dirty = true;
        return S.route;
      },
      clearRoute: function () {
        S.route = null;
        S.dirty = true;
      },
      getRoute: function () { return S.route; },
      getZoom: function () { return S.cam.z; },
      getView: function () { return { x: S.cam.x, y: S.cam.y, z: S.cam.z, W: S.W, H: S.H }; },
      reset: function () {
        flyTo(950, 120, 0.088, 620);
      },
      resize: function () { resize(); }
    };

    if (window.ResizeObserver) {
      new ResizeObserver(function () { resize(); }).observe(canvas.parentElement || canvas);
    } else {
      window.addEventListener('resize', resize);
    }

    resize();
    requestAnimationFrame(loop);
    return api;
  }

  return { create: create };
})();
