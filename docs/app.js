(() => {
  // Theme switcher
  const root = document.documentElement;
  const themeToggle = document.getElementById('themeToggle');
  const themeIcon = document.getElementById('themeIcon');
  const themeLabel = document.getElementById('themeLabel');

  const prefersLight = window.matchMedia && window.matchMedia('(prefers-color-scheme: light)').matches;
  const savedTheme = localStorage.getItem('swarmdesk-theme');
  setTheme(savedTheme || (prefersLight ? 'light' : 'dark'));

  themeToggle.addEventListener('click', () => {
    const next = root.getAttribute('data-theme') === 'dark' ? 'light' : 'dark';
    setTheme(next);
    localStorage.setItem('swarmdesk-theme', next);
  });

  function setTheme(theme) {
    root.setAttribute('data-theme', theme);
    if (theme === 'dark') {
      themeIcon.textContent = '☀';
      themeLabel.textContent = 'Light';
    } else {
      themeIcon.textContent = '☾';
      themeLabel.textContent = 'Dark';
    }
  }

  // Interactive 60fps Cursor Swarm Canvas
  const canvas = document.getElementById('swarmCanvas');
  const ctx = canvas.getContext('2d');
  const hudText = document.getElementById('hudText');
  const choreographySelect = document.getElementById('choreographySelect');
  const arrangeOnlyCheck = document.getElementById('arrangeOnlyCheck');
  const scatterBtn = document.getElementById('scatterBtn');
  const releaseSwarmBtn = document.getElementById('releaseSwarmBtn');

  const W = canvas.width;
  const H = canvas.height;
  const PALETTE = ['#38BDF8', '#818CF8', '#34D399', '#F472B6', '#FBBF24', '#A78BFA'];

  const SAMPLE_ITEMS = [
    { name: 'Recycle Bin', cat: 'system', color: '#94A3B8' },
    { name: 'VS Code', cat: 'app', color: '#38BDF8' },
    { name: 'Chrome', cat: 'app', color: '#60A5FA' },
    { name: 'Figma', cat: 'app', color: '#F472B6' },
    { name: 'Terminal', cat: 'app', color: '#34D399' },
    { name: 'Spotify', cat: 'app', color: '#4ADE80' },
    { name: 'Taxes_2025.pdf', cat: 'doc', color: '#FBBF24' },
    { name: 'Q4_Report.docx', cat: 'doc', color: '#FBBF24' },
    { name: 'Invoice_104.pdf', cat: 'doc', color: '#FBBF24' },
    { name: 'Notes.md', cat: 'doc', color: '#FBBF24' },
    { name: 'Budget.xlsx', cat: 'doc', color: '#FBBF24' },
    { name: 'Contract.pdf', cat: 'doc', color: '#FBBF24' },
    { name: 'Screenshot_42.png', cat: 'media', color: '#A78BFA' },
    { name: 'Hero_Render.png', cat: 'media', color: '#A78BFA' },
    { name: 'Demo_Clip.mp4', cat: 'media', color: '#A78BFA' },
    { name: 'Wallpaper.jpg', cat: 'media', color: '#A78BFA' },
    { name: 'Logo_Draft.svg', cat: 'media', color: '#A78BFA' },
    { name: 'SwarmDesk.zip', cat: 'archive', color: '#FB7185' },
    { name: 'SDK_Setup.msi', cat: 'archive', color: '#FB7185' },
    { name: 'Backup_09.7z', cat: 'archive', color: '#FB7185' },
    { name: 'main.cs', cat: 'code', color: '#34D399' },
    { name: 'index.html', cat: 'code', color: '#34D399' },
    { name: 'Work Projects', cat: 'folder', color: '#60CDFF' },
    { name: 'Personal', cat: 'folder', color: '#60CDFF' }
  ];

  let icons = [];
  let agents = [];
  let ripples = [];
  let sparkles = [];
  let folderBadges = [];
  let animRunning = false;
  let animStart = 0;
  let lastFrame = 0;

  function scatterIcons() {
    animRunning = false;
    agents = [];
    ripples = [];
    sparkles = [];
    folderBadges = [];

    icons = SAMPLE_ITEMS.map((item, idx) => {
      const col = idx % 8;
      const row = Math.floor(idx / 8);
      const jitterX = (Math.sin(idx * 17.3) * 0.5 + 0.5) * 90 - 45;
      const jitterY = (Math.cos(idx * 23.7) * 0.5 + 0.5) * 70 - 35;
      return {
        ...item,
        x: Math.max(58, Math.min(W - 88, 120 + col * 126 + jitterX)),
        y: Math.max(76, Math.min(H - 96, 110 + row * 125 + jitterY)),
        opacity: 1,
        sorted: false
      };
    });

    hudText.textContent = '24 scattered desktop icons ready — click "Release the Swarm"';
    drawFrame(0);
  }

  function buildTargets() {
    const arrangeOnly = arrangeOnlyCheck.checked;
    const targets = new Map();
    folderBadges = [];

    // Left zone: apps & system icons
    const apps = icons.filter(i => i.cat === 'app' || i.cat === 'system');
    apps.forEach((icon, i) => {
      const col = Math.floor(i / 4);
      const row = i % 4;
      targets.set(icon, { x: 74 + col * 92, y: 84 + row * 98, intoFolder: false });
    });

    // Right zone: folders
    const existingFolders = icons.filter(i => i.cat === 'folder');
    const createdFolders = arrangeOnly ? [] : [
      { name: 'Documents', color: '#FBBF24' },
      { name: 'Media & Shots', color: '#A78BFA' },
      { name: 'Code & Archives', color: '#34D399' }
    ];

    const allFolders = [...existingFolders.map(f => ({ name: f.name, color: f.color, existing: f })), ...createdFolders];
    const folderCoords = {};
    allFolders.forEach((f, i) => {
      const fx = W - 180 + (i % 2) * 92;
      const fy = 84 + Math.floor(i / 2) * 98;
      folderCoords[f.name] = { x: fx, y: fy };
      if (f.existing) {
        targets.set(f.existing, { x: fx, y: fy, intoFolder: false });
      } else {
        folderBadges.push({ name: f.name, color: f.color, x: fx, y: fy, scale: 0 });
      }
    });

    const loose = icons.filter(i => i.cat !== 'app' && i.cat !== 'system' && i.cat !== 'folder');
    loose.forEach((icon, i) => {
      if (!arrangeOnly) {
        let folderName = 'Documents';
        if (icon.cat === 'media') folderName = 'Media & Shots';
        else if (icon.cat === 'code' || icon.cat === 'archive') folderName = 'Code & Archives';
        const fc = folderCoords[folderName];
        targets.set(icon, { x: fc.x, y: fc.y, intoFolder: true });
      } else {
        const col = Math.floor(i / 4);
        const row = i % 4;
        targets.set(icon, { x: 380 + col * 92, y: 84 + row * 98, intoFolder: false });
      }
    });

    return targets;
  }

  function releaseSwarm() {
    if (animRunning) return;
    if (icons.every(i => i.sorted)) scatterIcons();

    const targets = buildTargets();
    const mode = choreographySelect.value;

    const list = icons.map(icon => ({ icon, tgt: targets.get(icon) }));
    if (mode === 'wave') {
      list.sort((a, b) => a.icon.x - b.icon.x);
    } else if (mode === 'vortex') {
      list.sort((a, b) => Math.atan2(a.icon.y - H / 2, a.icon.x - W / 2) - Math.atan2(b.icon.y - H / 2, b.icon.x - W / 2));
    }

    const stagger = 0.085;
    agents = list.map((entry, idx) => {
      const sx = entry.icon.x;
      const sy = entry.icon.y;
      const tx = entry.tgt.x;
      const ty = entry.tgt.y;
      const spawn = nearestEdge(sx, sy);
      const exit = nearestEdge(tx, ty);
      const dx = tx - sx;
      const dy = ty - sy;
      const dist = Math.hypot(dx, dy);
      const len = dist || 1;
      const px = -dy / len;
      const py = dx / len;
      const sign = mode === 'wave' ? -1 : (idx % 2 === 0 ? 1 : -1);
      const lift = Math.min(120, Math.max(36, dist * 0.28)) * sign;

      return {
        icon: entry.icon,
        intoFolder: entry.tgt.intoFolder,
        color: PALETTE[idx % PALETTE.length],
        delay: idx * stagger,
        approachDur: 0.48,
        carryDur: Math.min(1.35, Math.max(0.75, 0.65 + dist / 850)),
        exitDur: 0.45,
        spawn,
        src: { x: sx, y: sy },
        dst: { x: tx, y: ty },
        exit,
        c1: { x: sx + dx * 0.3 + px * lift, y: sy + dy * 0.3 + py * lift },
        c2: { x: sx + dx * 0.72 + px * lift * 0.7, y: sy + dy * 0.72 + py * lift * 0.7 },
        vortex: mode === 'vortex',
        swirlDir: idx % 2 === 0 ? 1 : -1,
        trail: [],
        pickedUp: false,
        dropped: false,
        tip: { x: spawn.x, y: spawn.y },
        opacity: 0,
        scale: 1
      };
    });

    ripples = [];
    sparkles = [];
    animRunning = true;
    animStart = performance.now();
    lastFrame = animStart;
    requestAnimationFrame(tick);
  }

  function nearestEdge(x, y) {
    const min = Math.min(x, W - x, y, H - y);
    if (min === x) return { x: -25, y };
    if (min === W - x) return { x: W + 25, y };
    if (min === y) return { x, y: -25 };
    return { x, y: H + 25 };
  }

  function tick(now) {
    const elapsed = (now - animStart) / 1000;
    const dt = Math.min(0.05, (now - lastFrame) / 1000);
    lastFrame = now;

    // Grow new folder badges
    folderBadges.forEach(fb => {
      fb.scale = Math.min(1, fb.scale + dt * 4);
    });

    let finished = 0;
    agents.forEach(a => {
      if (elapsed < a.delay) {
        a.opacity = 0;
        return;
      }

      const t = elapsed - a.delay;
      if (t < a.approachDur) {
        const u = easeOutCubic(t / a.approachDur);
        a.tip = {
          x: lerp(a.spawn.x, a.src.x, u),
          y: lerp(a.spawn.y, a.src.y, u)
        };
        a.opacity = Math.min(1, u * 2.5);
        a.scale = 1;
        pushTrail(a, a.tip);
      } else if (t < a.approachDur + a.carryDur) {
        if (!a.pickedUp) {
          a.pickedUp = true;
          ripples.push({ x: a.src.x, y: a.src.y, color: a.color, age: 0, dur: 0.45, maxR: 26 });
        }
        const rawU = (t - a.approachDur) / a.carryDur;
        const u = easeInOutCubic(rawU);
        let p = evalCubic(a.src, a.c1, a.c2, a.dst, u);
        if (a.vortex) {
          const env = Math.sin(rawU * Math.PI);
          const ang = rawU * Math.PI * 1.4 * a.swirlDir;
          p = { x: p.x + Math.cos(ang) * 58 * env, y: p.y + Math.sin(ang) * 58 * env };
        }
        a.tip = p;
        a.icon.x = p.x;
        a.icon.y = p.y;
        a.opacity = 1;
        a.scale = 0.88;
        pushTrail(a, p);
      } else if (t < a.approachDur + a.carryDur + a.exitDur) {
        if (!a.dropped) {
          a.dropped = true;
          a.icon.x = a.dst.x;
          a.icon.y = a.dst.y;
          a.icon.sorted = true;
          if (a.intoFolder) a.icon.opacity = 0;
          ripples.push({ x: a.dst.x, y: a.dst.y, color: a.color, age: 0, dur: 0.55, maxR: 34 });
          for (let k = 0; k < 7; k++) {
            const ang = (Math.PI * 2 * k) / 7;
            sparkles.push({
              x: a.dst.x,
              y: a.dst.y,
              vx: Math.cos(ang) * 68,
              vy: Math.sin(ang) * 68,
              color: a.color,
              age: 0,
              dur: 0.5
            });
          }
        }
        const u = (t - a.approachDur - a.carryDur) / a.exitDur;
        a.tip = {
          x: lerp(a.dst.x, a.exit.x, u * u),
          y: lerp(a.dst.y, a.exit.y, u * u)
        };
        a.opacity = 1 - u;
        a.scale = 1;
        pushTrail(a, a.tip);
      } else {
        finished++;
        a.opacity = 0;
        if (a.trail.length > 0) a.trail.shift();
      }
    });

    ripples = ripples.filter(r => (r.age += dt) < r.dur);
    sparkles = sparkles.filter(s => {
      s.age += dt;
      s.x += s.vx * dt;
      s.y += s.vy * dt;
      return s.age < s.dur;
    });

    const settled = agents.filter(a => a.dropped).length;
    hudText.textContent = settled < agents.length
      ? `SwarmDesk organizing... ${settled}/${agents.length}`
      : 'All 24 desktop icons organized cleanly!';

    drawFrame();

    if (finished < agents.length || ripples.length > 0 || sparkles.length > 0) {
      requestAnimationFrame(tick);
    } else {
      animRunning = false;
    }
  }

  function pushTrail(a, pt) {
    a.trail.push({ x: pt.x, y: pt.y });
    if (a.trail.length > 14) a.trail.shift();
  }

  function drawFrame() {
    ctx.clearRect(0, 0, W, H);

    // Subtle zone guides
    ctx.save();
    ctx.strokeStyle = 'rgba(96, 205, 255, 0.14)';
    ctx.setLineDash([5, 5]);
    ctx.strokeRect(24, 34, 240, H - 90);
    ctx.strokeRect(W - 238, 34, 214, H - 90);
    ctx.restore();

    // New folder badges
    folderBadges.forEach(fb => {
      if (fb.scale <= 0.01) return;
      drawDesktopTile(fb.x, fb.y, fb.name, fb.color, true, fb.scale);
    });

    // Desktop icons
    icons.forEach(ic => {
      if (ic.opacity <= 0.01) return;
      drawDesktopTile(ic.x, ic.y, ic.name, ic.color, ic.cat === 'folder', ic.opacity);
    });

    // Ripples
    ripples.forEach(r => {
      const p = r.age / r.dur;
      ctx.save();
      ctx.globalAlpha = 1 - p;
      ctx.strokeStyle = r.color;
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.arc(r.x, r.y, 6 + r.maxR * (1 - Math.pow(1 - p, 3)), 0, Math.PI * 2);
      ctx.stroke();
      ctx.restore();
    });

    // Sparkles
    sparkles.forEach(s => {
      const p = s.age / s.dur;
      ctx.save();
      ctx.globalAlpha = 1 - p;
      ctx.fillStyle = s.color;
      ctx.beginPath();
      ctx.arc(s.x, s.y, 2.5 * (1 - p * 0.4), 0, Math.PI * 2);
      ctx.fill();
      ctx.restore();
    });

    // Cursor trails & cursors
    agents.forEach(a => {
      if (a.trail.length > 1) {
        for (let i = 1; i < a.trail.length; i++) {
          const frac = i / a.trail.length;
          ctx.save();
          ctx.globalAlpha = frac * 0.6 * Math.max(0.35, a.opacity);
          ctx.strokeStyle = a.color;
          ctx.lineWidth = 1 + frac * 3;
          ctx.lineCap = 'round';
          ctx.beginPath();
          ctx.moveTo(a.trail[i - 1].x, a.trail[i - 1].y);
          ctx.lineTo(a.trail[i].x, a.trail[i].y);
          ctx.stroke();
          ctx.restore();
        }
      }

      if (a.opacity > 0.02) {
        drawCursor(a.tip.x, a.tip.y, a.color, a.opacity, a.scale);
      }
    });
  }

  function drawDesktopTile(x, y, label, accent, isFolder, alphaOrScale) {
    ctx.save();
    ctx.globalAlpha = Math.min(1, alphaOrScale);
    ctx.translate(x, y);

    // Tile icon
    ctx.fillStyle = isFolder ? accent : 'rgba(255, 255, 255, 0.14)';
    ctx.strokeStyle = isFolder ? 'rgba(255,255,255,0.45)' : accent;
    ctx.lineWidth = 1.5;
    roundRect(ctx, -17, -20, 34, 30, 6);
    ctx.fill();
    ctx.stroke();

    // Label
    ctx.fillStyle = '#f8fafc';
    ctx.font = '600 10.5px "Segoe UI Variable", "Segoe UI", sans-serif';
    ctx.textAlign = 'center';
    ctx.fillText(label.length > 13 ? label.slice(0, 12) + '…' : label, 0, 24);
    ctx.restore();
  }

  function drawCursor(x, y, accent, opacity, scale) {
    ctx.save();
    ctx.globalAlpha = opacity;
    ctx.translate(x, y);
    ctx.scale(scale, scale);

    ctx.beginPath();
    ctx.moveTo(0, 0);
    ctx.lineTo(0, 18);
    ctx.lineTo(4.6, 13.8);
    ctx.lineTo(7.8, 21);
    ctx.lineTo(10.5, 19.7);
    ctx.lineTo(7.3, 12.6);
    ctx.lineTo(13.2, 12.2);
    ctx.closePath();

    ctx.lineWidth = 2.6;
    ctx.strokeStyle = '#0f172a';
    ctx.stroke();
    ctx.fillStyle = '#ffffff';
    ctx.fill();
    ctx.lineWidth = 1.2;
    ctx.strokeStyle = accent;
    ctx.stroke();
    ctx.restore();
  }

  function roundRect(c, x, y, w, h, r) {
    c.beginPath();
    c.moveTo(x + r, y);
    c.arcTo(x + w, y, x + w, y + h, r);
    c.arcTo(x + w, y + h, x, y + h, r);
    c.arcTo(x, y + h, x, y, r);
    c.arcTo(x, y, x + w, y, r);
    c.closePath();
  }

  function lerp(a, b, t) { return a + (b - a) * t; }
  function easeOutCubic(t) { return 1 - Math.pow(1 - t, 3); }
  function easeInOutCubic(t) { return t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2; }
  function evalCubic(p0, p1, p2, p3, t) {
    const u = 1 - t;
    return {
      x: u * u * u * p0.x + 3 * u * u * t * p1.x + 3 * u * t * t * p2.x + t * t * t * p3.x,
      y: u * u * u * p0.y + 3 * u * u * t * p1.y + 3 * u * t * t * p2.y + t * t * t * p3.y
    };
  }

  scatterBtn.addEventListener('click', scatterIcons);
  releaseSwarmBtn.addEventListener('click', releaseSwarm);
  scatterIcons();
})();
