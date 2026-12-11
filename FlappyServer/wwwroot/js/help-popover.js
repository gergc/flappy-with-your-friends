export function bindHelpPopover(help, guide, onOpen) {
  let closeTimer;
  function position() {
    if (!guide.matches(':popover-open')) return;
    const anchor = help.getBoundingClientRect();
    const gap = 6, margin = 8;
    const above = Math.max(0, anchor.top - gap - margin);
    const below = Math.max(0, innerHeight - anchor.bottom - gap - margin);
    guide.style.maxHeight = Math.max(above, below) + 'px';
    const left = Math.min(anchor.right - guide.offsetWidth, innerWidth - guide.offsetWidth - margin);
    guide.style.left = Math.max(margin, left) + 'px';
    guide.style.top = (below >= guide.offsetHeight || below >= above
      ? anchor.bottom + gap : anchor.top - guide.offsetHeight - gap) + 'px';
  }
  guide.addEventListener('toggle', () => {
    if (guide.matches(':popover-open')) {
      position();
      Promise.resolve(onOpen()).then(position);
      window.addEventListener('resize', position);
      document.addEventListener('scroll', position, true);
    } else {
      window.removeEventListener('resize', position);
      document.removeEventListener('scroll', position, true);
    }
  });
  for (const element of [help, guide]) {
    element.addEventListener('pointerenter', event => {
      clearTimeout(closeTimer);
      if (event.pointerType === 'mouse') guide.showPopover();
    });
    element.addEventListener('pointerleave', event => {
      if (event.pointerType === 'mouse') closeTimer = setTimeout(() => guide.hidePopover(), 180);
    });
  }
}
