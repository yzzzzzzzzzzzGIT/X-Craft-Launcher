(() => {
  'use strict';
  let theme = 'twilight', frame = 0, islandMounted = false;
  const $ = (s) => document.querySelector(s);
  const screen = $('#screen'), dialog = $('#lightbox');
  const choices = [...document.querySelectorAll('[data-choice]')];
  const steps = [...document.querySelectorAll('[data-step]')];
  const frames = () => [
    { src: './assets/home-' + theme + '.webp', label: 'XCL / HOME', caption: (theme === 'twilight' ? '暮樱' : '晴屿') + ' · 启动器主页', alt: (theme === 'twilight' ? '深色暮樱' : '浅色晴屿') + '主页，包含版本选择、启动游戏按钮与运行环境。' },
    { src: './assets/install.webp', label: 'XCL / DOWNLOADS', caption: '下载中心 · 版本与加载器', alt: '启动器下载中心实机截图：所选游戏版本及其加载器安装选项。' },
    { src: './assets/world.webp', label: 'MINECRAFT / IN GAME', caption: '实机游玩 · 单人世界', alt: '通过 X Craft Launcher 启动的 Minecraft 单人世界：蓝天下的草原与河岸。' }
  ];
  function render() {
    const f = frames()[frame];
    screen.src = f.src; screen.alt = f.alt;
    screen.classList.remove('screen-enter');
    void screen.offsetWidth; screen.classList.add('screen-enter');
    $('#frame-caption').textContent = f.caption;
    $('#frame-label').textContent = f.label;
    steps.forEach((b,i) => b.setAttribute('aria-pressed', String(i === frame)));
  }
  choices.forEach((b) => b.addEventListener('click', () => {
    const next = b.dataset.choice; if (next === theme) return;
    if (next === 'island' && !islandMounted) {
      const picture = document.createElement('picture'), source = document.createElement('source'), img = new Image();
      source.media = '(max-width:900px)'; source.srcset = './assets/island-1000.webp'; img.alt = ''; img.width = 1840; img.height = 613; img.src = './assets/island-1840.webp'; picture.append(source,img); $('#island-vista').append(picture); islandMounted = true;
    }
    theme = next; document.documentElement.dataset.theme = theme;
    choices.forEach(c=>c.setAttribute('aria-pressed',String(c.dataset.choice === theme)));
    $('#scene-index').textContent = theme === 'twilight' ? '01' : '02';
    if (frame === 0) render();
  }));
  steps.forEach((b,i)=>b.addEventListener('click',()=>{ if (frame !== i) { frame = i; render(); } }));
  $('#zoom').addEventListener('click',()=>{
    const f=frames()[frame]; $('#big-screen').src=f.src; $('#big-screen').alt=f.alt; $('#big-caption').textContent=f.caption;
    if (typeof dialog.showModal === 'function') dialog.showModal(); else window.location.assign(f.src);
  });
  $('#close-zoom').addEventListener('click',()=>dialog.close());
  dialog.addEventListener('click',(e)=>{if(e.target===dialog){const box=dialog.getBoundingClientRect();if(e.clientX<box.left||e.clientX>box.right||e.clientY<box.top||e.clientY>box.bottom)dialog.close();}});
})();
