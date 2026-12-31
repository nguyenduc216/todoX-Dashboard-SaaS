(() => {
  // Shared by the /video/{slug} page and the landing video modal:
  // any [data-share-url] button opens the native share sheet or copies the link.
  async function share(button) {
    const url = button.dataset.shareUrl;
    if (!url) return;
    const absolute = new URL(url, window.location.origin).toString();
    const label = button.querySelector('span');
    const original = label ? label.textContent : '';

    if (navigator.share && window.matchMedia('(pointer: coarse)').matches) {
      try {
        await navigator.share({ title: button.dataset.shareTitle || document.title, url: absolute });
        return;
      } catch (error) {
        if (error && error.name === 'AbortError') return;
      }
    }

    try {
      await navigator.clipboard.writeText(absolute);
    } catch {
      window.prompt('Sao chép link video:', absolute);
      return;
    }
    if (label) {
      label.textContent = 'Đã sao chép link';
      window.setTimeout(() => { label.textContent = original; }, 2000);
    }
  }

  // iPhone/iPad ignore the download attribute for videos and open them in the system player instead of saving.
  // There the "Tải xuống" link fetches the file and opens the share sheet, whose "Lưu video" puts it in Photos.
  const isIos = /iPad|iPhone|iPod/.test(navigator.userAgent)
    || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
  const prepared = new WeakMap();

  async function saveOnIos(link) {
    const label = link.querySelector('span');
    const setLabel = text => { if (label) label.textContent = text; };
    // The popup reuses one link for every video, so the prepared file only counts for the address it came from.
    const saved = prepared.get(link);
    let file = saved && saved.href === link.href ? saved.file : null;
    const idleLabel = link.dataset.idleLabel || (label ? label.textContent : '');
    link.dataset.idleLabel = idleLabel;
    if (!file) {
      if (link.dataset.busy) return;
      link.dataset.busy = '1';
      setLabel('Đang chuẩn bị video…');
      try {
        const href = link.href;
        const response = await fetch(href, { credentials: 'same-origin' });
        const type = (response.headers.get('content-type') || '').split(';')[0];
        if (!response.ok || !type.startsWith('video/')) throw new Error('not a video');
        const blob = await response.blob();
        file = new File([blob], link.dataset.fileName || 'todox-video.mp4', { type: blob.type || type });
        prepared.set(link, { href, file });
      } catch {
        setLabel(idleLabel);
        window.location.href = link.href;
        return;
      } finally {
        delete link.dataset.busy;
      }
    }
    try {
      await navigator.share({ files: [file] });
      setLabel(idleLabel);
    } catch (error) {
      if (error && error.name === 'AbortError') { setLabel(idleLabel); return; }
      // Preparing took too long for iOS to treat the sheet as a reply to the tap: the next tap opens it at once.
      setLabel('Bấm lần nữa để lưu video');
    }
  }

  // A sample whose "Tự động full màn hình" option is on (data-auto-fullscreen): opening its link shows the video over
  // the whole screen and starts it with sound. Browsers only allow sound (and real full screen) after a tap, so when
  // sound is blocked the video plays muted and a "Bấm để bật tiếng" button in the middle turns it on with that tap.
  function autoFullscreen(media) {
    const video = media.querySelector('video');
    const unmute = media.querySelector('[data-vp-unmute]');
    const view = fullscreenViews.get(media);
    if (!video) return;
    const showUnmute = show => { if (unmute) unmute.hidden = !show; };

    if (view) view.enter();

    video.muted = false;
    const started = video.play();
    if (started && started.then) {
      started.then(() => showUnmute(video.muted)).catch(() => {
        video.muted = true;
        showUnmute(true);
        video.play().catch(() => {});
      });
    }

    if (unmute) unmute.addEventListener('click', event => {
      event.preventDefault();
      event.stopPropagation();
      video.muted = false;
      if (video.volume === 0) video.volume = 1;
      video.play().catch(() => {});
      showUnmute(false);
      if (view && view.isOpen()) view.enter();
    });
    video.addEventListener('volumechange', () => { if (!video.muted && video.volume > 0) showUnmute(false); });
  }

  // Full screen view with the floating TodoX button (video-fullscreen.js). Its menu uses the download link and the
  // share button that stand next to the video.
  const fullscreenViews = new Map();
  if (window.TodoXVideoFullscreen) {
    document.querySelectorAll('[data-video-fullscreen]').forEach(media => {
      const scope = media.closest('.vp-player, .vs-player');
      fullscreenViews.set(media, window.TodoXVideoFullscreen.attach(media, () => {
        const download = scope.querySelector('a[data-video-download]:not(.vfs-item):not([hidden])');
        const shareButton = scope.querySelector('[data-share-url]:not([hidden])');
        return {
          downloadUrl: download ? download.href : '',
          fileName: download ? download.dataset.fileName : '',
          shareUrl: shareButton ? shareButton.dataset.shareUrl : '',
          title: shareButton ? shareButton.dataset.shareTitle : ''
        };
      }));
    });
  }
  document.querySelectorAll('[data-auto-fullscreen]').forEach(autoFullscreen);

  document.addEventListener('click', event => {
    const link = event.target.closest('a[data-video-download]');
    if (link && isIos && navigator.canShare && navigator.canShare({ files: [new File([''], 'x.mp4', { type: 'video/mp4' })] })) {
      event.preventDefault();
      saveOnIos(link);
      return;
    }
    const button = event.target.closest('[data-share-url]');
    if (!button) return;
    event.preventDefault();
    share(button);
  });
})();
