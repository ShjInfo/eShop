document.addEventListener('click', event => {
    const chapter = event.target.closest('button[data-video][data-seek]');
    if (!chapter) return;

    const video = document.getElementById(chapter.dataset.video);
    if (!(video instanceof HTMLVideoElement)) return;

    video.currentTime = Number(chapter.dataset.seek);
    video.scrollIntoView({ block: 'nearest' });
    video.focus({ preventScroll: true });
    video.play().catch(() => {});
});
