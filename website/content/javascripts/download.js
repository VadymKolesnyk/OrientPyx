// The download page: marks the card of the visitor's system and shows each file's version, date and size. The links work
// without it (GitHub's «latest» addresses); a file the newest release does not have yet comes from the one before.
(function () {
  const RELEASES = "https://api.github.com/repos/VadymKolesnyk/OrientPyx/releases?per_page=10";
  let releases;

  function system() {
    const agent = navigator.userAgent;
    if (/Android|iPhone|iPad|iPod/i.test(agent) || (/Macintosh/.test(agent) && navigator.maxTouchPoints > 1)) return "phone";
    if (/Windows/i.test(agent)) return "windows";
    return /Macintosh|Mac OS X/i.test(agent) ? "mac" : "";
  }

  // "arm" (Apple M), "x86" (Intel) or "": only Chromium browsers tell; Safari and Firefox call every Mac an Intel one.
  async function processor() {
    try {
      return (await navigator.userAgentData.getHighEntropyValues(["architecture"])).architecture || "";
    } catch {
      return "";
    }
  }

  function load() {
    releases ??= fetch(RELEASES)
      .then(r => (r.ok ? r.json() : []))
      .then(list => list.filter(r => !r.draft && !r.prerelease))
      .catch(() => []);
    return releases;
  }

  async function show() {
    const grid = document.querySelector(".dl-grid");
    if (!grid) return;
    const os = system();
    const arch = os === "mac" ? await processor() : "";
    document.querySelector(".dl-phone").hidden = os !== "phone";
    for (const card of grid.querySelectorAll(".dl-card"))
      card.classList.toggle("dl-card--mine", card.dataset.os === os && (!arch || !card.dataset.arch || card.dataset.arch === arch));

    for (const release of (await load()).slice().reverse())      // the newest is written last and stays
      for (const asset of release.assets) {
        const link = grid.querySelector(`a[data-asset="${asset.name}"]`);
        if (!link) continue;
        link.href = asset.browser_download_url;
        const megabytes = `${Math.round(asset.size / 1048576)} МБ`;
        link.title = `${asset.name}, ${megabytes}`;
        const meta = grid.querySelector(`[data-meta="${asset.name}"]`);
        if (meta)
          meta.textContent = [`Версія ${release.tag_name.replace(/^v/, "")}`,
            new Date(release.published_at).toLocaleDateString("uk-UA"), megabytes].join(" · ");
      }
  }

  // Material swaps pages without a reload (navigation.instant): run on every page shown.
  document$.subscribe(show);
})();
