/* 淘街 · 地图电商 Demo —— 数据层
 * 坐标系：以杭州西湖东岸为原点的本地平面坐标（单位：米，x 向东，y 向北）
 * 真实经纬度由 toLatLng() 换算，用于展示与浏览器定位反查
 */
window.TMAP_DATA = (function () {
  'use strict';

  var ORIGIN = { lat: 30.26, lng: 120.145 };
  var M_LAT = 110540;
  var M_LNG = 96200;

  function toLatLng(x, y) {
    return { lat: ORIGIN.lat + y / M_LAT, lng: ORIGIN.lng + x / M_LNG };
  }
  function toWorld(lat, lng) {
    return { x: (lng - ORIGIN.lng) * M_LNG, y: (lat - ORIGIN.lat) * M_LAT };
  }
  function inPoly(x, y, poly) {
    var inside = false;
    for (var i = 0, j = poly.length - 1; i < poly.length; j = i++) {
      var xi = poly[i][0], yi = poly[i][1], xj = poly[j][0], yj = poly[j][1];
      if ((yi > y) !== (yj > y) && x < ((xj - xi) * (y - yi)) / (yj - yi) + xi) inside = !inside;
    }
    return inside;
  }
  function dist(a, b) {
    return Math.hypot(a.x - b.x, a.y - b.y);
  }

  /* ---------------- 地形 ---------------- */

  var LAKE = [
    [520, 190], [300, 165], [96, 96], [-40, -30], [-150, -250], [-390, -430],
    [-640, -710], [-910, -1050], [-1160, -1450], [-1335, -1900], [-1425, -2350],
    [-1385, -2800], [-1200, -3150], [-880, -3330], [-450, -3300], [-120, -3100],
    [150, -2850], [330, -2550], [450, -2200], [520, -1850], [560, -1450],
    [600, -1050], [640, -650], [610, -250]
  ];

  var PARKS = [
    { name: '孤山', island: true, pts: [[-60, -70], [150, -50], [250, 80], [120, 210], [-110, 170], [-190, 40]] },
    { name: '黄龙洞公园', pts: [[-1260, 520], [-960, 470], [-830, 660], [-990, 840], [-1230, 790]] },
    { name: '杭州植物园', pts: [[-2900, -1200], [-2340, -1350], [-2190, -900], [-2700, -690]] },
    { name: '花港观鱼', island: true, pts: [[-700, -2510], [-350, -2570], [-280, -2280], [-640, -2220]] },
    { name: '城北体育公园', pts: [[-900, 2600], [-400, 2560], [-350, 2900], [-880, 2930]] }
  ];

  var RIVERS = [
    { name: '京杭大运河', w: 72, pts: [[-2700, 3600], [-2250, 3000], [-1930, 2400], [-1770, 1800], [-1660, 1200], [-1610, 700], [-1720, 300]] },
    { name: '中河', w: 34, pts: [[2100, -3100], [2110, -2200], [2090, -1200], [2110, -200], [2080, 900], [2100, 1900], [2120, 2900]] }
  ];

  /* ---------------- 道路 ---------------- */

  var ROADS = [];
  function addRoad(name, pts, w, kind) {
    ROADS.push({ name: name, pts: pts, w: w, kind: kind || 'major' });
  }

  addRoad('环城北路', [[-3600, 1750], [4200, 1750]], 66);
  addRoad('体育场路', [[-3400, 1250], [4000, 1250]], 58);
  addRoad('凤起路', [[-2600, 820], [3800, 820]], 54);
  addRoad('庆春路', [[-1800, 380], [3800, 380]], 58);
  addRoad('解放路', [[500, -350], [3400, -350]], 50);
  addRoad('西湖大道', [[600, -760], [3200, -760]], 50);
  addRoad('河坊街', [[900, -1150], [3000, -1150]], 38);
  addRoad('北山街', [[-2820, 210], [450, 210]], 38);
  addRoad('天目山路', [[-4200, 1950], [2600, 1950]], 60);
  addRoad('文三路', [[-4200, 2500], [2400, 2500]], 54);
  addRoad('文一西路', [[-4600, 3100], [2000, 3100]], 58);
  addRoad('之江路', [[-3600, -3100], [3600, -3100]], 52);
  addRoad('莫干山路', [[-2350, -600], [-2350, 3300]], 54);
  addRoad('湖墅南路', [[-1750, -300], [-1750, 3000]], 44);
  addRoad('武林路', [[950, 600], [950, 2400]], 38);
  addRoad('延安路', [[1500, -2200], [1500, 2600]], 58);
  addRoad('建国路', [[2900, -2000], [2900, 3200]], 48);
  addRoad('秋涛路', [[3800, -2400], [3800, 3000]], 54);
  addRoad('曙光路', [[-3400, -600], [-2600, -250], [-1800, 150], [-1100, 420], [-400, 600]], 48);
  addRoad('灵隐路', [[-3400, 300], [-2900, 650], [-2400, 950], [-1900, 1150]], 36);
  addRoad('南山路', [[900, -3000], [820, -2600], [760, -2200], [700, -1800], [660, -1400], [660, -1000], [660, -600], [640, -250], [600, 120]], 44);

  addRoad('中河高架', [[2150, -3200], [2150, 2900]], 32, 'highway');
  addRoad('上塘高架', [[-1000, 1500], [-1000, 3400]], 30, 'highway');
  addRoad('秋石高架', [[3200, -2600], [3200, 3400]], 30, 'highway');

  function cutByLake(a, b, w) {
    var len = Math.hypot(b[0] - a[0], b[1] - a[1]);
    var n = Math.max(1, Math.ceil(len / 60));
    var out = [];
    var run = null;
    for (var i = 0; i <= n; i++) {
      var t = i / n;
      var x = a[0] + (b[0] - a[0]) * t;
      var y = a[1] + (b[1] - a[1]) * t;
      if (!inPoly(x, y, LAKE)) {
        if (!run) run = [x, y];
      } else if (run) {
        out.push([run, [x, y]]);
        run = null;
      }
    }
    if (run) out.push([run, [b[0], b[1]]]);
    return out
      .map(function (seg) { return { name: '', pts: seg, w: w, kind: 'minor' }; })
      .filter(function (r) { return Math.hypot(r.pts[1][0] - r.pts[0][0], r.pts[1][1] - r.pts[0][1]) > 45; });
  }

  var vMajors = [-2350, -1750, 950, 1500, 2150, 2900, 3800];
  for (var gx = -3300; gx <= 4100; gx += 740) {
    var skipV = false;
    for (var vi = 0; vi < vMajors.length; vi++) if (Math.abs(vMajors[vi] - gx) < 170) skipV = true;
    if (skipV) continue;
    cutByLake([gx, -2900], [gx, 3400], 18).forEach(function (r) { ROADS.push(r); });
  }
  var hMajors = [1750, 1250, 820, 380, -350, -760, -1150, -3100, 1950, 2500, 3100, 120];
  for (var gy = -2700; gy <= 3300; gy += 620) {
    var skipH = false;
    for (var hi = 0; hi < hMajors.length; hi++) if (Math.abs(hMajors[hi] - gy) < 150) skipH = true;
    if (skipH) continue;
    cutByLake([-3400, gy], [4100, gy], 18).forEach(function (r) { ROADS.push(r); });
  }

  /* ---------------- 地铁 ---------------- */

  var METRO = [
    {
      name: '1号线', color: '#e4393c',
      pts: [[1250, 1780], [1520, 1160], [1560, 460], [1520, -160], [1480, -800], [1520, -1420], [1620, -1900], [1900, -2300], [2400, -2620]],
      stations: [0, 2, 3, 5, 6, 8]
    },
    {
      name: '2号线', color: '#0093d5',
      pts: [[-700, 3200], [200, 2620], [1050, 2050], [1750, 1450], [2300, 900], [2700, 420]],
      stations: [1, 3, 4]
    },
    {
      name: '4号线', color: '#7ac143',
      pts: [[-2400, -1500], [-900, -1900], [600, -2120], [1800, -2250], [2900, -2380]],
      stations: [1, 2, 4]
    },
    {
      name: '5号线', color: '#9548b8',
      pts: [[-2800, 1900], [-1100, 1650], [600, 1520], [2100, 1400], [3000, 1330]],
      stations: [1, 2, 3]
    }
  ];

  var POIS = [
    { n: '西湖', x: -260, y: -900, size: 15, tier: 1 },
    { n: '孤山', x: 60, y: 90, size: 11, tier: 2 },
    { n: '武林广场', x: 1580, y: 1620, size: 12, tier: 1 },
    { n: '杭州大厦', x: 1620, y: 1800, size: 11, tier: 2 },
    { n: '湖滨银泰', x: 2080, y: -1330, size: 12, tier: 1 },
    { n: '河坊街', x: 2050, y: -1120, size: 12, tier: 1 },
    { n: '城站火车站', x: 2620, y: -2520, size: 12, tier: 1 },
    { n: '黄龙体育中心', x: -1150, y: 700, size: 12, tier: 2 },
    { n: '京杭大运河', x: -1880, y: 2350, size: 12, tier: 2 },
    { n: '西湖文化广场', x: 2380, y: 2450, size: 12, tier: 2 },
    { n: '西溪湿地', x: -5200, y: 2600, size: 13, tier: 1 }
  ];

  /* ---------------- 地图 ---------------- */

  var MAP = {
    bg: '#f4f0e8',
    water: '#c9e2f1',
    waterEdge: '#b3d5ea',
    park: '#dfeacf',
    land: '#f4f0e8',
    minorFill: '#fbf9f4',
    minorCase: '#ebe4d7',
    majorFill: '#ffffff',
    majorCase: '#e6ddcd',
    hwFill: '#ffe3a6',
    hwCase: '#e9cd8e',
    label: '#8d8474',
    labelStrong: '#6b6355'
  };

  /* ---------------- 分类 ---------------- */

  var CATEGORIES = [
    { id: 'all', name: '全部', icon: '🧭' },
    { id: 'digital', name: '数码', icon: '📱' },
    { id: 'fresh', name: '生鲜', icon: '🥬' },
    { id: 'clothes', name: '服饰', icon: '👕' },
    { id: 'home', name: '家居', icon: '🛋️' },
    { id: 'beauty', name: '美妆', icon: '💄' },
    { id: 'sport', name: '运动', icon: '👟' },
    { id: 'food', name: '餐饮', icon: '🍜' },
    { id: 'baby', name: '母婴', icon: '🍼' },
    { id: 'life', name: '生活', icon: '💐' }
  ];

  /* ---------------- 门店 ---------------- */

  var STORES = [
    {
      id: 's1', name: '湖滨银泰in77 · Apple 授权店', short: 'Apple 授权店', cat: 'digital',
      x: 2060, y: -1360, rating: 4.9, reviews: '2.3万', orders: '1.8万/月',
      addr: '上城区延安路 湖滨银泰in77 C区 2F', hours: '10:00 - 22:00',
      mode: ['到店自提', '同城 2h 达'], promo: '以旧换新补贴 ¥600',
      emoji: '📱', g: 1,
      desc: 'Apple 官方授权，支持现场验机、以旧换新与 14 天无理由。',
      products: [
        { n: 'iPhone 17 Pro 256G 深空黑', p: 8999, o: 9999, s: '1.2万', e: '📱' },
        { n: 'AirPods Pro 3 降噪耳机', p: 1799, o: 1899, s: '3.4万', e: '🎧' },
        { n: 'iPad Air 11 英寸 M4', p: 4799, o: 5199, s: '6.8千', e: '💻' },
        { n: 'Apple Watch S11 45mm', p: 3199, o: 3499, s: '9.2千', e: '⌚' }
      ]
    },
    {
      id: 's2', name: '盒马鲜生 · 西湖店', short: '盒马鲜生', cat: 'fresh',
      x: 1720, y: -1080, rating: 4.7, reviews: '8.6千', orders: '2.6万/月',
      addr: '上城区湖滨路 18 号 B1', hours: '08:00 - 22:30',
      mode: ['30 分钟达', '活鲜现杀'], promo: '满 99 减 20 · 免配送费',
      emoji: '🥬', g: 2,
      desc: '3 公里内 30 分钟送达，水产现场宰杀，自有前置仓直发。',
      products: [
        { n: '鲜活波士顿龙虾 500g', p: 129, o: 168, s: '4.1千', e: '🦞' },
        { n: '有机高山娃娃菜 3 棵', p: 9.9, o: 12.9, s: '6.7万', e: '🥬' },
        { n: '日日鲜牛奶 950ml', p: 14.8, o: 16.8, s: '8.3万', e: '🥛' }
      ]
    },
    {
      id: 's3', name: '优衣库 · 龙翔桥店', short: '优衣库', cat: 'clothes',
      x: 1960, y: -1520, rating: 4.6, reviews: '1.1万', orders: '9.4千/月',
      addr: '上城区延安路 217 号 龙翔桥地铁站 C 口', hours: '10:00 - 22:00',
      mode: ['到店自提', '30 天退换'], promo: '秋季新品 2 件 9 折',
      emoji: '👕', g: 3,
      desc: '地铁 1 号线 C 口直连，扫码自提柜 24 小时可用。',
      products: [
        { n: '摇粒绒立领外套 男女同款', p: 199, o: 249, s: '3.2万', e: '🧥' },
        { n: 'AIRism 圆领 T 恤', p: 79, o: 99, s: '12万', e: '👕' },
        { n: 'Blocktech 防风连帽衫', p: 299, o: 399, s: '5.6千', e: '🧥' }
      ]
    },
    {
      id: 's4', name: '小米之家 · 武林广场店', short: '小米之家', cat: 'digital',
      x: 1600, y: 1560, rating: 4.8, reviews: '1.7万', orders: '1.2万/月',
      addr: '拱墅区体育场路 218 号 1F', hours: '09:30 - 21:30',
      mode: ['到店自提', '现场贴膜'], promo: '家电以旧换新 最高补 ¥1000',
      emoji: '🔌', g: 4,
      desc: '全屋智能体验区，支持现场刷机、贴膜与 1 小时快修。',
      products: [
        { n: '小米 15 Ultra 16+512', p: 6499, o: 6999, s: '2.8万', e: '📱' },
        { n: '米家扫地机器人 X30', p: 2799, o: 3299, s: '1.4万', e: '🤖' },
        { n: '小米电视 S Pro 65"', p: 3999, o: 4599, s: '3.1千', e: '📺' }
      ]
    },
    {
      id: 's5', name: '杭州大厦 · MUJI 无印良品', short: 'MUJI 无印良品', cat: 'home',
      x: 1650, y: 1740, rating: 4.7, reviews: '6.2千', orders: '4.8千/月',
      addr: '拱墅区武林路 181 号 杭州大厦 B 座 3F', hours: '10:00 - 22:00',
      mode: ['到店自提', '会员积分'], promo: '香薰系列 8 折',
      emoji: '🛋️', g: 5,
      desc: '家居生活选品店，支持免费量尺与 7 天无理由。',
      products: [
        { n: '超声波香薰机 中号', p: 299, o: 369, s: '1.9万', e: '🕯️' },
        { n: '亚麻四件套 双人 1.8m', p: 899, o: 1099, s: '3.4千', e: '🛏️' },
        { n: 'PP 收纳箱 50L ×2', p: 159, o: 199, s: '7.7千', e: '📦' }
      ]
    },
    {
      id: 's6', name: '山姆会员店 · 城西店', short: '山姆会员店', cat: 'fresh',
      x: -5480, y: 1820, rating: 4.8, reviews: '2.9万', orders: '3.1万/月',
      addr: '西湖区文一西路 969 号', hours: '08:00 - 22:00',
      mode: ['极速达', '整箱批发'], promo: '新会员首单立减 ¥50',
      emoji: '🛒', g: 6,
      desc: '大包装仓储会员店，极速达覆盖 5 公里，冷链全程温控。',
      products: [
        { n: '澳洲谷饲牛排 1.2kg', p: 219, o: 259, s: '2.4万', e: '🥩' },
        { n: '瑞士卷 12 枚装', p: 59.9, o: 69.9, s: '9.1万', e: '🍰' },
        { n: '依云矿泉水 24×500ml', p: 99, o: 129, s: '5.2万', e: '💧' }
      ]
    },
    {
      id: 's7', name: '迪卡侬 · 黄龙店', short: '迪卡侬', cat: 'sport',
      x: -960, y: 660, rating: 4.5, reviews: '3.8千', orders: '2.2千/月',
      addr: '西湖区曙光路 122 号', hours: '09:00 - 21:00',
      mode: ['到店自提', '免费调试'], promo: '骑行装备满 500 减 60',
      emoji: '🚲', g: 1,
      desc: '自带 200 米试骑道与维修工位，自行车免费调试。',
      products: [
        { n: 'RC500 公路车 700C', p: 2999, o: 3499, s: '1.2千', e: '🚲' },
        { n: 'Kiprun 缓震跑鞋', p: 349, o: 399, s: '8.9千', e: '👟' },
        { n: '露营天幕 3×3m', p: 499, o: 599, s: '2.1千', e: '⛺' }
      ]
    },
    {
      id: 's8', name: '屈臣氏 · 凤起路店', short: '屈臣氏', cat: 'beauty',
      x: 2310, y: 330, rating: 4.4, reviews: '5.1千', orders: '6.3千/月',
      addr: '拱墅区凤起路 476 号 1F', hours: '09:00 - 22:00',
      mode: ['到店自提', '1 小时达'], promo: '面膜买二送一',
      emoji: '💄', g: 2,
      desc: '美妆个护连锁，支持线上订购门店 1 小时送达。',
      products: [
        { n: '安热沙小金瓶 60ml', p: 219, o: 258, s: '3.6万', e: '🧴' },
        { n: '珂润润浸保湿面霜 40g', p: 159, o: 189, s: '1.8万', e: '🧴' },
        { n: '欧莱雅复颜眼霜 15ml', p: 189, o: 239, s: '9.4千', e: '💄' }
      ]
    },
    {
      id: 's9', name: '花点时间 · 南山路店', short: '花点时间', cat: 'life',
      x: 780, y: -2100, rating: 4.9, reviews: '2.7千', orders: '1.6千/月',
      addr: '西湖区南山路 147 号', hours: '09:00 - 20:00',
      mode: ['同城 3h 达', '到店自提'], promo: '周花订阅首月 5 折',
      emoji: '💐', g: 3,
      desc: '每周一束鲜花订阅，门店现包，冷链同城配送。',
      products: [
        { n: '厄瓜多尔玫瑰花束 20 枝', p: 168, o: 228, s: '4.4千', e: '🌹' },
        { n: '四季花束 混合装', p: 99, o: 129, s: '1.2万', e: '💐' },
        { n: '北欧陶瓷花瓶 磨砂白', p: 128, o: 168, s: '3.1千', e: '🏺' }
      ]
    },
    {
      id: 's10', name: '菜鸟驿站 · 文三路店', short: '菜鸟驿站', cat: 'life',
      x: -1350, y: 2100, rating: 4.6, reviews: '1.9千', orders: '—',
      addr: '西湖区文三路 90 号 沿街', hours: '08:00 - 21:30',
      mode: ['免费代收', '24h 柜机'], promo: '寄件首单立减 ¥5',
      emoji: '📦', g: 4,
      desc: '包裹代收代寄，24 小时智能柜，支持地图一键导航取件。',
      products: [
        { n: '寄件服务 · 省内次日达', p: 8, o: 12, s: '12万', e: '📮' },
        { n: '纸箱打包套装 M 号', p: 6.9, o: 9.9, s: '3.4万', e: '📦' }
      ]
    },
    {
      id: 's11', name: '瑞幸咖啡 · 河坊街店', short: '瑞幸咖啡', cat: 'food',
      x: 2400, y: -2050, rating: 4.7, reviews: '1.3万', orders: '4.2万/月',
      addr: '上城区河坊街 121 号', hours: '07:30 - 22:00',
      mode: ['自提', '15 分钟达'], promo: '首杯 9.9 元',
      emoji: '☕', g: 5,
      desc: '下单后 5 分钟出杯，沿线写字楼集中配送。',
      products: [
        { n: '生椰拿铁 大杯', p: 9.9, o: 19.9, s: '28万', e: '☕' },
        { n: '厚乳拿铁 大杯', p: 12.9, o: 22.9, s: '15万', e: '🥤' },
        { n: '抹茶瑞纳冰', p: 16.9, o: 26.9, s: '6.8万', e: '🧋' }
      ]
    },
    {
      id: 's12', name: '知味观 · 仁和路总店', short: '知味观', cat: 'food',
      x: 1060, y: -1440, rating: 4.8, reviews: '3.4万', orders: '2.1万/月',
      addr: '上城区仁和路 83 号', hours: '10:00 - 21:00',
      mode: ['堂食', '外带自提'], promo: '百年老店 · 小笼买一送一',
      emoji: '🥟', g: 6,
      desc: '1913 年老字号，招牌小笼与猫耳朵，支持线上预订取餐。',
      products: [
        { n: '鲜肉小笼 8 只', p: 26, o: 30, s: '9.8万', e: '🥟' },
        { n: '猫耳朵 4 人份', p: 22, o: 26, s: '4.1万', e: '🍜' },
        { n: '定胜糕礼盒 6 枚', p: 38, o: 48, s: '2.2万', e: '🍡' }
      ]
    },
    {
      id: 's13', name: '孩子王 · 庆春路店', short: '孩子王', cat: 'baby',
      x: 2690, y: -330, rating: 4.5, reviews: '2.9千', orders: '1.1千/月',
      addr: '上城区庆春路 158 号 3F', hours: '10:00 - 21:00',
      mode: ['到店自提', '同城 4h 达'], promo: '奶粉 2 罐立减 ¥40',
      emoji: '🍼', g: 1,
      desc: '母婴全品类，门店提供育婴师咨询与爬行体验区。',
      products: [
        { n: 'a2 至初 3 段 900g', p: 328, o: 358, s: '5.6千', e: '🍼' },
        { n: '好奇铂金装 L 号 42 片', p: 89, o: 119, s: '3.3万', e: '🧷' },
        { n: '婴儿推车 轻便折叠', p: 1299, o: 1699, s: '1.4千', e: '🛒' }
      ]
    },
    {
      id: 's14', name: '网易严选 · 西湖文化广场店', short: '网易严选', cat: 'home',
      x: 2400, y: 2430, rating: 4.6, reviews: '4.4千', orders: '3.9千/月',
      addr: '拱墅区西湖文化广场 19 号 2F', hours: '10:00 - 22:00',
      mode: ['到店自提', '次日达'], promo: '床品第 2 件半价',
      emoji: '🏠', g: 2,
      desc: '严选自营家居，支持门店体验后线上下单。',
      products: [
        { n: '全棉针织四件套 1.8m', p: 469, o: 599, s: '2.7万', e: '🛏️' },
        { n: '人体工学椅 3D 扶手', p: 1299, o: 1699, s: '1.1万', e: '🪑' },
        { n: '香薰蜡烛 雪松 200g', p: 79, o: 99, s: '6.2千', e: '🕯️' }
      ]
    },
    {
      id: 's15', name: 'lululemon · 湖滨店', short: 'lululemon', cat: 'sport',
      x: 2200, y: -1000, rating: 4.8, reviews: '8.8千', orders: '5.1千/月',
      addr: '上城区湖滨路 22 号 1F', hours: '10:00 - 22:00',
      mode: ['到店自提', '免费改裤长'], promo: '瑜伽套装 8.5 折',
      emoji: '🧘', g: 3,
      desc: '门店提供免费裤长修改与瑜伽课程预约，试穿预约制。',
      products: [
        { n: 'Align 高腰瑜伽裤 25"', p: 850, o: 950, s: '2.9万', e: '🧘' },
        { n: 'Scuba 卫衣 宽松版', p: 980, o: 1180, s: '7.6千', e: '👕' },
        { n: 'Everywhere 腰包 1L', p: 380, o: 420, s: '4.5万', e: '🎒' }
      ]
    }
  ];

  var USER_DEFAULT = { x: 2210, y: 550, label: '凤起路 · 中山北路口', source: 'demo' };

  STORES.forEach(function (s) {
    var ll = toLatLng(s.x, s.y);
    s.lat = ll.lat;
    s.lng = ll.lng;
    var c = null;
    for (var i = 0; i < CATEGORIES.length; i++) if (CATEGORIES[i].id === s.cat) c = CATEGORIES[i];
    s.catName = c ? c.name : '';
    s.catIcon = c ? c.icon : '🛍️';
  });

  return {
    ORIGIN: ORIGIN,
    toLatLng: toLatLng,
    toWorld: toWorld,
    inPoly: inPoly,
    dist: dist,
    LAKE: LAKE,
    PARKS: PARKS,
    RIVERS: RIVERS,
    ROADS: ROADS,
    METRO: METRO,
    POIS: POIS,
    MAP: MAP,
    CATEGORIES: CATEGORIES,
    STORES: STORES,
    USER_DEFAULT: USER_DEFAULT
  };
})();
