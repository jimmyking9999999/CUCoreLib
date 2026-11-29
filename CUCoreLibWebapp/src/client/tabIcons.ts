import { tabIcons } from "../tabIcons.ts";

export function bindTabIconGallery(host: HTMLElement): void {
  const colors = tabIcons.map((icon) => icon.color);
  const tiles = Array.from(host.querySelectorAll<HTMLButtonElement>(".tab-icon-tile"));
  const colorInput = host.querySelector<HTMLInputElement>("[data-color]")!;
  const swatch = host.querySelector<HTMLElement>("[data-swatch]")!;
  let selected = 0;

  const paint = (index: number) => {
    tiles[index].querySelector("g")?.setAttribute("fill", colors[index]);
    if (index !== selected) return;
    colorInput.value = colors[index];
    swatch.style.background = colors[index];
  };

  const strip = host.querySelector<HTMLElement>(".tab-icon-strip")!;

  const select = (index: number) => {
    selected = index;
    tiles.forEach((tile, i) => tile.setAttribute("aria-selected", String(i === index)));
    const tileBox = tiles[index].getBoundingClientRect();
    const stripBox = strip.getBoundingClientRect();
    const offset = tileBox.left - stripBox.left - (stripBox.width - tileBox.width) / 2;
    strip.scrollTo({ left: strip.scrollLeft + offset, behavior: "smooth" });
    paint(index);
  };

  strip.addEventListener("wheel", (event) => {
    if (Math.abs(event.deltaY) <= Math.abs(event.deltaX)) return;
    const max = strip.scrollWidth - strip.clientWidth;
    const next = strip.scrollLeft + event.deltaY;
    if ((next <= 0 && strip.scrollLeft <= 0) || (next >= max && strip.scrollLeft >= max)) return;
    event.preventDefault();
    strip.scrollLeft = next;
  }, { passive: false });

  strip.addEventListener("keydown", (event) => {
    const step = event.key === "ArrowRight" ? 1 : event.key === "ArrowLeft" ? -1 : 0;
    if (!step) return;
    event.preventDefault();
    const next = Math.min(tiles.length - 1, Math.max(0, selected + step));
    select(next);
    tiles[next].focus();
  });

  host.addEventListener("click", (event) => {
    const target = event.target as HTMLElement;
    const tile = target.closest<HTMLButtonElement>(".tab-icon-tile");
    if (tile) select(Number(tile.dataset.icon));
    else if (target.closest("[data-download]")) download(selected);
  });

  colorInput.addEventListener("input", () => {
    colors[selected] = colorInput.value;
    paint(selected);
  });

  function download(index: number): void {
    const icon = tabIcons[index];
    const canvas = document.createElement("canvas");
    canvas.width = 8;
    canvas.height = 8;
    const context = canvas.getContext("2d")!;
    context.fillStyle = colors[index];
    icon.rows.forEach((row, y) => {
      for (let x = 0; x < row.length; x++) if (row[x] === "#") context.fillRect(x, y, 1, 1);
    });

    canvas.toBlob((blob) => {
      if (!blob) return;
      const link = document.createElement("a");
      link.href = URL.createObjectURL(blob);
      link.download = `tab_${icon.name}.png`;
      link.click();
      URL.revokeObjectURL(link.href);
    }, "image/png");
  }
}
