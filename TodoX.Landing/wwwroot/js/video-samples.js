(() => {
  const menu = document.querySelector('.menu-toggle');
  const nav = document.getElementById('navigation');
  menu.addEventListener('click', () => {
    const open = menu.getAttribute('aria-expanded') !== 'true';
    menu.setAttribute('aria-expanded', String(open));
    nav.classList.toggle('open', open);
  });

  const filters = document.getElementById('sampleFilters');
  const status = document.getElementById('sampleStatus');
  const grid = document.getElementById('sampleGrid');
  const player = document.getElementById('samplePlayer');
  const playerVideo = document.getElementById('samplePlayerVideo');
  const shareButton = document.getElementById('samplePlayerShare');
  const downloadLink = document.getElementById('samplePlayerDownload');
  const validSharePath = path => typeof path === 'string' && /^\/mau-video\/[a-z0-9-]+$/.test(path);
  const validMedia = (url, folder) => typeof url === 'string' && new RegExp(`^/media/landing/video-samples/${folder}/[a-f0-9]{32}\\.[a-z0-9]+$`).test(url);
  const el = (tag, className, text) => {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined) node.textContent = text;
    return node;
  };

  let groups = [];
  let videos = [];
  let current = '';
  // True while the address bar shows a sample's own link pushed by openPlayer.
  let pushedSample = false;

  const openPlayer = video => {
    document.getElementById('samplePlayerTitle').textContent = video.title;
    document.getElementById('samplePlayerDescription').textContent = video.description || '';
    player.classList.toggle('is-portrait', video.aspectRatio === '9:16');
    playerVideo.poster = video.posterUrl;
    playerVideo.src = video.videoUrl;
    const sharePath = validSharePath(video.sharePath) ? video.sharePath : '';
    shareButton.hidden = !sharePath;
    if (downloadLink) {
      downloadLink.hidden = !sharePath;
      downloadLink.href = sharePath ? `${sharePath}/tai-xuong` : '#';
      downloadLink.dataset.fileName = `todox-${sharePath.split('/').pop()}${/\.webm$/.test(video.videoUrl) ? '.webm' : '.mp4'}`;
    }
    shareButton.dataset.shareUrl = sharePath;
    shareButton.dataset.shareTitle = video.title;
    if (sharePath && window.location.pathname !== sharePath) {
      history.pushState({ sample: sharePath }, '', sharePath);
      pushedSample = true;
    }
    player.showModal();
    playerVideo.play().catch(() => {});
  };
  const closePlayer = () => { if (player.open) player.close(); };
  document.getElementById('samplePlayerClose').addEventListener('click', closePlayer);
  // A click on the dialog's own padding also targets the dialog, so only close for clicks
  // that land outside its box (the backdrop); otherwise the popup closes and the address
  // bar falls back to /mau-video while the viewer is still watching.
  player.addEventListener('click', event => {
    if (event.target !== player) return;
    const box = player.getBoundingClientRect();
    const inside = event.clientX >= box.left && event.clientX <= box.right && event.clientY >= box.top && event.clientY <= box.bottom;
    if (!inside) closePlayer();
  });
  player.addEventListener('close', () => {
    playerVideo.pause();
    playerVideo.removeAttribute('src');
    playerVideo.load();
    if (pushedSample) {
      pushedSample = false;
      history.back();
    }
  });

  const card = video => {
    const article = el('article', video.aspectRatio === '16:9' ? 'vs-card is-landscape' : 'vs-card');
    const thumb = el('button', 'vs-thumb');
    thumb.type = 'button';
    thumb.setAttribute('aria-label', `Xem video ${video.title}`);
    thumb.addEventListener('click', () => openPlayer(video));
    const image = el('img');
    image.src = video.posterUrl;
    image.alt = '';
    image.loading = 'lazy';
    const icon = el('i', 'fa-solid fa-play');
    icon.setAttribute('aria-hidden', 'true');
    thumb.append(image, icon, el('span', 'vs-ratio', video.aspectRatio));
    const body = el('div', 'vs-body');
    const heading = el('h2');
    if (validSharePath(video.sharePath)) {
      // Real link for crawlers, copy-link and new tabs; a plain click opens the player in place.
      const link = el('a', '', video.title);
      link.href = video.sharePath;
      link.addEventListener('click', event => {
        if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        openPlayer(video);
      });
      heading.append(link);
    } else {
      heading.textContent = video.title;
    }
    body.append(el('span', 'vs-group', video.groupName), heading);
    // Always present (even empty) so every card keeps the same two-line description area.
    const description = el('p', '', video.description || '');
    if (video.description) description.title = video.description;
    body.append(description);
    article.append(thumb, body);
    return article;
  };

  const render = () => {
    filters.querySelectorAll('.vs-filter').forEach(button => button.setAttribute('aria-pressed', String(button.dataset.group === current)));
    grid.replaceChildren(...videos.filter(video => !current || video.groupCode === current).map(card));
  };

  const groupFromUrl = () => {
    const code = new URLSearchParams(window.location.search).get('nhom') || '';
    return groups.some(group => group.code === code) ? code : '';
  };

  const filterButton = (code, name, count) => {
    const button = el('button', 'vs-filter', name);
    button.type = 'button';
    button.dataset.group = code;
    button.append(el('small', '', String(count)));
    button.addEventListener('click', () => {
      current = code;
      history.pushState(null, '', code ? `/mau-video?nhom=${encodeURIComponent(code)}` : '/mau-video');
      render();
    });
    return button;
  };

  window.addEventListener('popstate', () => {
    if (player.open && !window.location.pathname.startsWith('/mau-video/')) {
      pushedSample = false;
      player.close();
    }
    current = groupFromUrl();
    render();
  });

  fetch('/api/landing/video-samples', { credentials: 'same-origin' })
    .then(response => { if (!response.ok) throw new Error('Samples unavailable'); return response.json(); })
    .then(catalog => {
      videos = (Array.isArray(catalog.videos) ? catalog.videos : []).filter(video => video && typeof video.title === 'string' && validMedia(video.videoUrl, 'videos') && validMedia(video.posterUrl, 'posters'));
      groups = (Array.isArray(catalog.groups) ? catalog.groups : []).filter(group => group && typeof group.code === 'string' && group.code && typeof group.name === 'string');
      status.textContent = '';
      if (!videos.length) { document.getElementById('sampleEmpty').hidden = false; return; }
      if (groups.length) {
        filters.replaceChildren(filterButton('', 'Tất cả', videos.length), ...groups.map(group => filterButton(group.code, group.name, group.count)));
        filters.hidden = false;
        document.getElementById('sampleLead').hidden = false;
      }
      current = groupFromUrl();
      render();
    })
    .catch(() => {
      status.textContent = '';
      document.getElementById('sampleEmptyTitle').textContent = 'Kho mẫu video tạm thời chưa sẵn sàng';
      document.getElementById('sampleEmptyText').textContent = 'Bạn vui lòng quay lại sau ít phút, hoặc khám phá dịch vụ video của TodoX trong lúc chờ.';
      document.getElementById('sampleEmpty').hidden = false;
    });
})();
