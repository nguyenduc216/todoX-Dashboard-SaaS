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
    let file = prepared.get(link);
    if (!file) {
      if (link.dataset.busy) return;
      link.dataset.busy = '1';
      setLabel('Đang chuẩn bị video…');
      try {
        const response = await fetch(link.href, { credentials: 'same-origin' });
        const type = (response.headers.get('content-type') || '').split(';')[0];
        if (!response.ok || !type.startsWith('video/')) throw new Error('not a video');
        const blob = await response.blob();
        file = new File([blob], link.dataset.fileName || 'todox-video.mp4', { type: blob.type || type });
        prepared.set(link, file);
      } catch {
        setLabel('Tải xuống');
        window.location.href = link.href;
        return;
      } finally {
        delete link.dataset.busy;
      }
    }
    try {
      await navigator.share({ files: [file] });
      setLabel('Tải xuống');
    } catch (error) {
      if (error && error.name === 'AbortError') { setLabel('Tải xuống'); return; }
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
    const close = media.querySelector('[data-vp-close]');
    if (!video) return;
    let realFullscreen = false;

    const requestRealFullscreen = () => {
      if (document.fullscreenElement || document.webkitFullscreenElement) return;
      const request = media.requestFullscreen || media.webkitRequestFullscreen;
      if (!request) return; // iPhone: the full-window view is used as is.
      try {
        const result = request.call(media);
        if (result && result.catch) result.catch(() => {});
      } catch { /* not allowed without a tap */ }
    };
    const showUnmute = show => { if (unmute) unmute.hidden = !show; };
    const exit = () => {
      media.classList.remove('is-immersive');
      document.documentElement.classList.remove('vp-immersive-open');
      if (close) close.hidden = true;
      if (document.fullscreenElement && document.exitFullscreen) document.exitFullscreen().catch(() => {});
      else if (document.webkitFullscreenElement && document.webkitExitFullscreen) document.webkitExitFullscreen();
    };

    media.classList.add('is-immersive');
    document.documentElement.classList.add('vp-immersive-open');
    if (close) close.hidden = false;
    requestRealFullscreen();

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
      if (media.classList.contains('is-immersive')) requestRealFullscreen();
    });
    video.addEventListener('volumechange', () => { if (!video.muted && video.volume > 0) showUnmute(false); });
    if (close) close.addEventListener('click', event => { event.preventDefault(); exit(); });
    document.addEventListener('keydown', event => {
      if (event.key === 'Escape' && media.classList.contains('is-immersive')) exit();
    });
    // Leaving the browser's full screen (Esc, back gesture) also closes the full-window view.
    const onFullscreenChange = () => {
      const current = document.fullscreenElement || document.webkitFullscreenElement;
      if (current === media) realFullscreen = true;
      else if (realFullscreen) { realFullscreen = false; exit(); }
    };
    document.addEventListener('fullscreenchange', onFullscreenChange);
    document.addEventListener('webkitfullscreenchange', onFullscreenChange);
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
