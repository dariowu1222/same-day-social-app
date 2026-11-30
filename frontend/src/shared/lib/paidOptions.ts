/**
 * 付費功能（feature/paid-options）開了沒：建置時常數 __PAID_OPTIONS__，只有 `vite --mode paid` 是 true。
 *
 * 用的地方一律直接寫 `__PAID_OPTIONS__`，不要包成匯出的常數再 import——
 * 建置時 Vite 會把它原地換成字面上的 false，`false ? lazy(...) : null`、`false && ...`
 * 這種分支才會被確定刪掉。包成別的模組的常數的話，打包器不一定看得出它永遠是 false，
 * 付費畫面就會被打包進主線（2026-11-29 實測過：包成常數時主線的包裡真的有付費畫面）。
 *
 * 付費畫面一律用 `__PAID_OPTIONS__ ? lazy(() => import(...)) : null` 引入，不要直接 import。
 */
declare global {
  const __PAID_OPTIONS__: boolean
}

export {}
