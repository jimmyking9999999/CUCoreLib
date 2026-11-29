// It's cheaper to do it this way, and my firebase is pay-as-you-go -w-
import { escapeHtml } from "./generators.ts";

export type TabIcon = { name: string; color: string; rows: string[] };

export const tabIcons: TabIcon[] = [
  { name: "alchemy", color: "#b07cff", rows: [
    "..####..",
    "...##...",
    "...##...",
    "..#..#..",
    ".#....#.",
    "#.####.#",
    "#.####.#",
    ".######."
  ] },
  { name: "jewelry", color: "#69d2ff", rows: [
    "........",
    ".######.",
    "#......#",
    "########",
    ".#....#.",
    "..#..#..",
    "...##...",
    "........"
  ] },
  { name: "sword", color: "#d8dde6", rows: [
    "......##",
    ".....###",
    "....###.",
    ".#.###..",
    "..#.#...",
    "..##....",
    ".#..#...",
    "#......."
  ] },
  { name: "shield", color: "#c9a04f", rows: [
    "########",
    "#......#",
    "#.####.#",
    "#.####.#",
    "#.####.#",
    ".#.##.#.",
    "..#..#..",
    "...##..."
  ] },
  { name: "book", color: "#c46a4a", rows: [
    ".######.",
    "#.#....#",
    "#.#.##.#",
    "#.#....#",
    "#.#....#",
    "#.######",
    "#.#....#",
    ".######."
  ] },
  { name: "skull", color: "#e8e3d3", rows: [
    ".######.",
    "########",
    "#..##..#",
    "#..##..#",
    "###..###",
    ".######.",
    ".#.##.#.",
    "..####.."
  ] },
  { name: "heart", color: "#ff5f7e", rows: [
    ".##..##.",
    "########",
    "########",
    "########",
    ".######.",
    "..####..",
    "...##...",
    "........"
  ] },
  { name: "star", color: "#ffd84a", rows: [
    "...##...",
    "...##...",
    "########",
    ".######.",
    "..####..",
    "..####..",
    ".##..##.",
    ".#....#."
  ] },
  { name: "leaf", color: "#62d26f", rows: [
    "....####",
    "...###.#",
    "..###.##",
    ".###.###",
    ".##.###.",
    ".#.###..",
    "#.##....",
    "#......."
  ] },
  { name: "mushroom", color: "#ff7a4d", rows: [
    "..####..",
    ".######.",
    "##.##.##",
    "########",
    "..#..#..",
    "..#..#..",
    "..####..",
    "........"
  ] },
  { name: "fish", color: "#5fb7ff", rows: [
    "........",
    "...####.",
    "#.#....#",
    "###..#.#",
    "###....#",
    "#.#....#",
    "...####.",
    "........"
  ] },
  { name: "gear", color: "#a3a9b5", rows: [
    "...##...",
    ".######.",
    ".##..##.",
    "##....##",
    "##....##",
    ".##..##.",
    ".######.",
    "...##..."
  ] },
  { name: "bolt", color: "#fff36b", rows: [
    "....###.",
    "...###..",
    "..###...",
    ".######.",
    "...###..",
    "..###...",
    ".##.....",
    "#......."
  ] },
  { name: "flame", color: "#ff9a3c", rows: [
    "...#....",
    "...##...",
    "..####..",
    ".#####.#",
    ".##.####",
    "##...###",
    "##...##.",
    ".#####.."
  ] },
  { name: "key", color: "#ffcf5a", rows: [
    "........",
    ".##.....",
    "#..#....",
    "#..#####",
    "#..#.#.#",
    ".##.....",
    "........",
    "........"
  ] },
  { name: "coin", color: "#f2c14e", rows: [
    "..####..",
    ".#....#.",
    "#.####.#",
    "#.####.#",
    "#.####.#",
    "#.####.#",
    ".#....#.",
    "..####.."
  ] },
  { name: "bone", color: "#efe6cf", rows: [
    "........",
    "........",
    "##....##",
    ".######.",
    ".######.",
    "##....##",
    "........",
    "........"
  ] },
  { name: "eye", color: "#7de0c9", rows: [
    "........",
    "..####..",
    ".#....#.",
    "#..##..#",
    "#..##..#",
    ".#....#.",
    "..####..",
    "........"
  ] },
  { name: "moon", color: "#c8d3ff", rows: [
    "..####..",
    ".###....",
    "###.....",
    "###.....",
    "###.....",
    "###.....",
    ".###....",
    "..####.."
  ] },
  { name: "arrow", color: "#b7895a", rows: [
    ".....###",
    "......##",
    ".....#.#",
    "....#...",
    "...#....",
    "#.#.....",
    "##......",
    "###....."
  ] },
];

export function tabIconRects(rows: string[]): string {
  let rects = "";
  rows.forEach((row, y) => {
    for (let x = 0; x < row.length; x++) {
      if (row[x] !== "#") continue;
      const start = x;
      while (row[x + 1] === "#") x++;
      rects += `<rect x="${start}" y="${y}" width="${x - start + 1}" height="1"/>`;
    }
  });
  return rects;
}

export function tabIconSvg(icon: TabIcon, color = icon.color): string {
  return `<svg class="tab-icon-svg" viewBox="0 0 8 8" shape-rendering="crispEdges" aria-hidden="true"><g fill="${color}">${tabIconRects(icon.rows)}</g></svg>`;
}

export function tabIconGalleryHtml(): string {
  const first = tabIcons[0];
  return `
    <div class="tab-icon-panel">
      <div class="tab-icon-strip" role="listbox" aria-label="Tab icons" aria-orientation="horizontal">
        ${tabIcons.map((icon, index) => `
          <button class="tab-icon-tile" type="button" role="option" data-icon="${index}" aria-selected="${index === 0}" aria-label="${escapeHtml(icon.name)}" title="${escapeHtml(icon.name)}">${tabIconSvg(icon)}</button>`).join("")}
      </div>
    </div>
    <div class="tab-icon-actions">
      <label class="copy-button tab-icon-color">
        <span class="tab-icon-swatch" data-swatch style="background:${first.color}"></span>Color
        <input type="color" data-color value="${first.color}" aria-label="Icon color">
      </label>
      <button class="copy-button" type="button" data-download>Download</button>
    </div>`;
}
