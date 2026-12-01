/*
 * 必须在 cap.min.js 之前加载。
 *
 * 验证组件默认从 jsDelivr 拉两个 wasm,这里改成本站自带的那两份(版本与 cap.min.js 配套,
 * 服务端校验用的也是同一个 hashwx.wasm)。登录页不该因为一个 CDN 挂了、或在某些地区被墙了就登不进去。
 * 用绝对地址:求解器跑在 blob: 来源的 Worker 里,相对路径在那里解析不出本站。
 */
window.CAP_CUSTOM_WASM_URL = new URL('/lib/cap/cap_wasm_bg.wasm', location.href).href;
window.CAP_CUSTOM_HASHWX_URL = new URL('/lib/cap/hashwx.wasm', location.href).href;
