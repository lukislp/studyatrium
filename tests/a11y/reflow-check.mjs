// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

// The per-element reflow check shared by the text scale specs. Measuring the document alone is not enough: the
// app shell clips sideways overflow (html/body overflow:hidden, .main-content overflow-x:hidden, base.css), so
// a card that is too wide never makes the page scroll, it is simply cut off at the right edge. Every visible
// element must therefore lie inside the window itself, unless it sits in a container that scrolls sideways on
// purpose (a .chart-scroll, the tab bar, the calendar grid, a table wrapper).

/**
 * Elements that stick out of the window on the left or right, outermost first (a child of an element that is
 * already listed is left out, it adds nothing). Each entry names the element, its edges and the start of its text.
 * Runs in the page: pass it to page.evaluate.
 */
export function elementsOutsideWindow(tolerance = 1) {
  const width = window.innerWidth;
  // The page's own scroll areas only ever scroll vertically; anything they clip sideways is lost.
  const pageScroller = (el) => el === document.documentElement || el === document.body || el.classList.contains('main-content');
  const scrollsSideways = (el) => {
    for (let p = el.parentElement; p; p = p.parentElement) {
      if (pageScroller(p)) return false;
      const overflow = getComputedStyle(p).overflowX;
      if (overflow === 'auto' || overflow === 'scroll') return true;
    }
    return false;
  };
  const outside = (el) => {
    const r = el.getBoundingClientRect();
    return r.width > 0 && r.height > 0 && (r.right > width + tolerance || r.left < -tolerance);
  };
  const result = [];
  for (const el of document.body.querySelectorAll('*')) {
    if (!outside(el)) continue;
    // Text for assistive technology only (a chart's data table, state words) is clipped to one pixel on purpose.
    if (el.closest('.visually-hidden')) continue;
    if (getComputedStyle(el).visibility === 'hidden') continue;
    if (scrollsSideways(el)) continue;
    if (el.parentElement && outside(el.parentElement) && !scrollsSideways(el.parentElement)) continue;
    const r = el.getBoundingClientRect();
    const name = `${el.tagName.toLowerCase()}${[...el.classList].map((c) => `.${c}`).join('')}`;
    const text = (el.innerText || el.getAttribute('aria-label') || '').replace(/\s+/g, ' ').trim().slice(0, 40);
    result.push(`${name} [${Math.round(r.left)}..${Math.round(r.right)} of ${width}] "${text}"`);
  }
  return result;
}
