(() => {
  // Full screen view for the sample videos (/mau-video popup, /mau-video/{slug}, /video/{slug}).
  // The browser's own full screen shows only the <video> element, so nothing of ours can sit on top of it.
  // Here the box around the video goes full screen instead, with a round TodoX button that can be dragged and
  // opens a menu: thu nhỏ, tải video xuống, copy link, chia sẻ.
  // Where the browser has no full screen for a box (iPhone, some in-app browsers) the box fills the window.
  const DRAG_THRESHOLD = 6;
  const EDGE = 10;
  const CONTROL_BAR = 84; // Room for the video's own control bar under the button's first position.

  const el = (tag, className, attributes = {}) => {
    const node = document.createElement(tag);
    node.className = className;
    Object.entries(attributes).forEach(([name, value]) => node.setAttribute(name, value));
    if (tag === 'button') node.type = 'button';
    return node;
  };
  const icon = name => el('i', name, { 'aria-hidden': 'true' });
  const fullscreenElement = () => document.fullscreenElement || document.webkitFullscreenElement || null;
  const clamp = (value, min, max) => Math.min(Math.max(value, min), Math.max(min, max));

  function attach(media, source) {
    const video = media.querySelector('video');
    let immersive = false;
    let ownFullscreen = false;
    // Centre of the button as a fraction of the free area, so it keeps its place when the phone is rotated.
    let position = null;

    const openButton = el('button', 'vfs-open-button', { 'aria-label': 'Xem toàn màn hình', title: 'Xem toàn màn hình' });
    openButton.append(icon('fa-solid fa-expand'));
    const closeButton = el('button', 'vfs-close', { 'aria-label': 'Thu nhỏ video', title: 'Thu nhỏ' });
    closeButton.append(icon('fa-solid fa-xmark'));
    closeButton.hidden = true;

    const bubble = el('div', 'vfs-bubble');
    bubble.hidden = true;
    const bubbleButton = el('button', 'vfs-bubble-button', {
      'aria-label': 'Thu nhỏ, tải, chia sẻ video', title: 'Thu nhỏ, tải, chia sẻ', 'aria-expanded': 'false'
    });
    const menu = el('div', 'vfs-menu');
    menu.hidden = true;
    const item = (tag, iconName, text) => {
      const node = el(tag, 'vfs-item');
      const label = document.createElement('span');
      label.textContent = text;
      node.append(icon(iconName), label);
      return node;
    };
    const shrinkItem = item('button', 'fa-solid fa-compress', 'Thu nhỏ');
    // video-share.js handles a[data-video-download] (on iPhone it opens the "Lưu video" sheet).
    const downloadItem = item('a', 'fa-solid fa-download', 'Tải video xuống');
    downloadItem.rel = 'nofollow';
    downloadItem.setAttribute('download', '');
    downloadItem.setAttribute('data-video-download', '');
    const copyItem = item('button', 'fa-solid fa-link', 'Copy link');
    const shareItem = item('button', 'fa-solid fa-share-nodes', 'Chia sẻ');
    menu.append(shrinkItem, downloadItem, copyItem, shareItem);
    bubble.append(bubbleButton, menu);
    media.classList.add('vfs');
    media.append(openButton, closeButton, bubble);
    // Chrome/Edge/Android: one full screen button instead of two.
    if (video.controlsList) video.controlsList.add('nofullscreen');

    const flash = (node, text) => {
      const label = node.querySelector('span');
      node.dataset.label = node.dataset.label || label.textContent;
      label.textContent = text;
      window.clearTimeout(node.flashTimer);
      node.flashTimer = window.setTimeout(() => { label.textContent = node.dataset.label; }, 2000);
    };

    const setMenu = open => {
      if (open) {
        const { downloadUrl, fileName, shareUrl } = source();
        downloadItem.hidden = !downloadUrl;
        if (downloadUrl) downloadItem.href = downloadUrl;
        if (fileName) downloadItem.dataset.fileName = fileName; else delete downloadItem.dataset.fileName;
        copyItem.hidden = shareItem.hidden = !shareUrl;
      }
      menu.hidden = !open;
      bubble.classList.toggle('is-open', open);
      bubbleButton.setAttribute('aria-expanded', String(open));
    };

    const place = (left, top) => {
      const maxLeft = media.clientWidth - bubble.offsetWidth - EDGE;
      const maxTop = media.clientHeight - bubble.offsetHeight - EDGE;
      const x = clamp(left, EDGE, maxLeft);
      const y = clamp(top, EDGE, maxTop);
      bubble.style.left = `${x}px`;
      bubble.style.top = `${y}px`;
      // The menu opens towards the middle of the screen.
      bubble.classList.toggle('opens-right', x + bubble.offsetWidth / 2 < media.clientWidth / 2);
      bubble.classList.toggle('opens-down', y + bubble.offsetHeight / 2 < media.clientHeight / 2);
      return { x: (x - EDGE) / Math.max(1, maxLeft - EDGE), y: (y - EDGE) / Math.max(1, maxTop - EDGE) };
    };
    const restore = () => {
      if (!immersive) return;
      const width = media.clientWidth - bubble.offsetWidth - 2 * EDGE;
      const height = media.clientHeight - bubble.offsetHeight - 2 * EDGE;
      if (position) place(EDGE + position.x * width, EDGE + position.y * height);
      else place(EDGE + width, EDGE + height - CONTROL_BAR);
    };

    const requestRealFullscreen = () => {
      if (fullscreenElement() === media) return;
      const request = media.requestFullscreen || media.webkitRequestFullscreen;
      if (!request) return; // iPhone: the full-window view is used as is.
      try {
        const result = request.call(media);
        if (result && result.catch) result.catch(() => {});
      } catch { /* not allowed without a tap */ }
    };
    const leaveRealFullscreen = () => {
      if (document.fullscreenElement && document.exitFullscreen) document.exitFullscreen().catch(() => {});
      else if (document.webkitFullscreenElement && document.webkitExitFullscreen) document.webkitExitFullscreen();
    };
    const show = () => {
      if (immersive) return;
      immersive = true;
      media.classList.add('is-immersive');
      document.documentElement.classList.add('vfs-open');
      closeButton.hidden = false;
      bubble.hidden = false;
      setMenu(false);
      restore();
    };
    const enter = () => { show(); requestRealFullscreen(); };
    const exit = () => {
      if (!immersive) return;
      immersive = false;
      setMenu(false);
      media.classList.remove('is-immersive');
      document.documentElement.classList.remove('vfs-open');
      closeButton.hidden = true;
      bubble.hidden = true;
      if (fullscreenElement() === media) leaveRealFullscreen();
    };

    const onFullscreenChange = () => {
      const current = fullscreenElement();
      if (current === media) {
        ownFullscreen = true;
        // A wide video on a phone held upright: turn it, as the browser's own full screen does.
        const orientation = window.screen.orientation;
        if (video.videoWidth > video.videoHeight && orientation && orientation.lock) {
          orientation.lock('landscape').catch(() => {});
        }
      } else if (current === video) {
        // The browser's own button (Firefox, Safari) or a double click: swap to our view, which has the TodoX button.
        ownFullscreen = false;
        show();
        leaveRealFullscreen();
      } else if (ownFullscreen) {
        // Esc or the phone's back gesture closed the browser's full screen: close our view too.
        ownFullscreen = false;
        exit();
      }
      restore();
    };
    document.addEventListener('fullscreenchange', onFullscreenChange);
    document.addEventListener('webkitfullscreenchange', onFullscreenChange);
    window.addEventListener('resize', restore);

    // The /mau-video popup can close under us (the phone's back gesture).
    const popup = media.closest('dialog');
    if (popup) popup.addEventListener('close', exit);

    openButton.addEventListener('click', enter);
    closeButton.addEventListener('click', exit);
    shrinkItem.addEventListener('click', exit);

    let drag = null;
    let dragged = false;
    bubbleButton.addEventListener('pointerdown', event => {
      if (event.button !== 0) return;
      dragged = false;
      drag = { id: event.pointerId, x: event.clientX, y: event.clientY, left: bubble.offsetLeft, top: bubble.offsetTop };
      bubbleButton.setPointerCapture(event.pointerId);
    });
    bubbleButton.addEventListener('pointermove', event => {
      if (!drag || event.pointerId !== drag.id) return;
      const dx = event.clientX - drag.x;
      const dy = event.clientY - drag.y;
      if (!dragged && Math.hypot(dx, dy) < DRAG_THRESHOLD) return;
      if (!dragged) { dragged = true; setMenu(false); bubble.classList.add('is-dragging'); }
      position = place(drag.left + dx, drag.top + dy);
    });
    const endDrag = () => { drag = null; bubble.classList.remove('is-dragging'); };
    bubbleButton.addEventListener('pointerup', endDrag);
    bubbleButton.addEventListener('pointercancel', endDrag);
    bubbleButton.addEventListener('click', event => {
      // The click that ends a drag must not open the menu; keyboard clicks (detail 0) always count.
      if (dragged && event.detail !== 0) { dragged = false; return; }
      setMenu(menu.hidden);
    });
    media.addEventListener('pointerdown', event => { if (!menu.hidden && !bubble.contains(event.target)) setMenu(false); });

    const copyLink = async node => {
      const url = new URL(source().shareUrl, window.location.origin).toString();
      try {
        await navigator.clipboard.writeText(url);
      } catch {
        // In-app browsers without clipboard access. The field sits in the menu: a popup makes the rest of the page inert.
        const field = el('textarea', '', { readonly: '', style: 'position:absolute;opacity:0;width:1px;height:1px' });
        field.value = url;
        menu.append(field);
        field.select();
        const copied = document.execCommand('copy');
        field.remove();
        if (!copied) { flash(node, 'Chưa copy được link'); return; }
      }
      flash(node, 'Đã copy link');
    };
    copyItem.addEventListener('click', () => copyLink(copyItem));
    shareItem.addEventListener('click', async () => {
      const { shareUrl, title } = source();
      const url = new URL(shareUrl, window.location.origin).toString();
      if (!navigator.share) { copyLink(shareItem); return; }
      try {
        await navigator.share({ title: title || document.title, url });
      } catch (error) {
        if (!error || error.name !== 'AbortError') copyLink(shareItem);
      }
    });

    // Capture phase, before the popup's own Esc handling: Esc closes the menu, then the full screen view.
    window.addEventListener('keydown', event => {
      if (event.key !== 'Escape' || !immersive) return;
      event.preventDefault();
      event.stopPropagation();
      if (menu.hidden) exit(); else { setMenu(false); bubbleButton.focus(); }
    }, true);

    return { enter, exit, isOpen: () => immersive };
  }

  window.TodoXVideoFullscreen = { attach };
})();
