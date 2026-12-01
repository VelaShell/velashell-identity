/*
 * 认证页的一点点交互。刻意不引任何框架 —— 这几件事加起来一百来行,
 * 而登录页是整个生态里最不该因为一个 CDN 挂了就打不开的一页。
 * 每一项都是渐进增强:脚本没加载,表单照样能提交。
 */
(function () {
  'use strict';

  /* ---- 口令明文切换 --------------------------------------------------------
     口令输错三次的人里,多数只是没发现大写锁定开着。 */
  document.querySelectorAll('[data-reveal]').forEach(function (button) {
    button.addEventListener('click', function () {
      var input = document.getElementById(button.getAttribute('data-reveal'));
      if (!input) return;
      var shown = input.type === 'text';
      input.type = shown ? 'password' : 'text';
      button.setAttribute('aria-label', shown ? '显示口令' : '隐藏口令');
      button.classList.toggle('is-on', !shown);
    });
  });

  /* ---- 大写锁定提示 -------------------------------------------------------- */
  document.querySelectorAll('[data-caps-warn]').forEach(function (input) {
    var field = input.closest('.field');
    var hint = field ? field.querySelector('.caps-hint') : null;
    if (!hint) return;
    var update = function (event) {
      if (typeof event.getModifierState !== 'function') return;
      hint.hidden = !event.getModifierState('CapsLock');
    };
    input.addEventListener('keydown', update);
    input.addEventListener('keyup', update);
    input.addEventListener('blur', function () {
      hint.hidden = true;
    });
  });

  /* ---- 防重复提交 ----------------------------------------------------------
     网络慢的时候,连点两下"登录"会发出两次口令校验 —— 第二次带着已经失效的防伪令牌,
     用户看到的是一个莫名其妙的错误页。提交后把按钮锁住,并给出"正在处理"的反馈。 */
  document.querySelectorAll('form[data-submit-once]').forEach(function (form) {
    form.addEventListener('submit', function (event) {
      if (form.getAttribute('data-submitting') === 'true') {
        event.preventDefault();
        return;
      }
      form.setAttribute('data-submitting', 'true');
      var button = form.querySelector('button[type="submit"]');
      if (!button) return;
      // 延后一拍再禁用:同步禁用的话,有的浏览器会因为提交按钮被禁用而取消这次提交。
      setTimeout(function () {
        button.disabled = true;
        button.classList.add('is-busy');
        var busy = button.getAttribute('data-busy-text');
        if (busy) button.textContent = busy;
      }, 0);
    });
  });

  /* ---- 口令强度 ------------------------------------------------------------
     只做长度与字符类别这几条**能自己判断**的:不臆测词典、不给"很安全"这种承诺。
     真正的口令策略在服务端(AccountStore),这里只是让人在提交之前就看见结论。 */
  var LABELS = ['太短', '偏弱', '一般', '不错', '很强'];

  document.querySelectorAll('[data-strength-for]').forEach(function (meter) {
    var input = document.getElementById(meter.getAttribute('data-strength-for'));
    var userNameInput = document.getElementById(meter.getAttribute('data-strength-username') || '');
    var min = parseInt(meter.getAttribute('data-strength-min') || '8', 10) || 8;
    if (!input) return;

    var rulesDef = [
      { label: '至少 ' + min + ' 位', test: function (value) { return value.length >= min; } },
      { label: '含数字', test: function (value) { return /\d/.test(value); } },
      { label: '含大小写', test: function (value) { return /[a-z]/.test(value) && /[A-Z]/.test(value); } }
    ];
    if (userNameInput) {
      rulesDef.push({ label: '不与用户名相同', test: function (value, userName) { return !userName || value.toLowerCase() !== userName.toLowerCase(); } });
    } else {
      rulesDef.push({ label: '含符号', test: function (value) { return /[^A-Za-z0-9]/.test(value); } });
    }

    var bars = document.createElement('div');
    bars.className = 'strength-bars';
    bars.innerHTML = '<i></i><i></i><i></i><i></i>';

    var meta = document.createElement('div');
    meta.className = 'strength-meta';
    var label = document.createElement('span');
    label.className = 'strength-label';
    var tail = document.createElement('span');
    meta.appendChild(label);
    meta.appendChild(tail);

    var rules = document.createElement('div');
    rules.className = 'strength-rules';
    var ruleNodes = rulesDef.map(function (rule) {
      var node = document.createElement('span');
      node.textContent = rule.label;
      rules.appendChild(node);
      return node;
    });

    meter.appendChild(bars);
    meter.appendChild(meta);
    meter.appendChild(rules);

    function refresh() {
      var value = input.value || '';
      var userName = userNameInput ? userNameInput.value : '';
      var met = rulesDef.map(function (rule, index) {
        var ok = value.length > 0 && rule.test(value, userName);
        ruleNodes[index].className = ok ? 'met' : '';
        return ok;
      });
      var score = met.filter(Boolean).length;
      // 没达到最小长度,其它几条满足得再多也是"太短" —— 服务端会直接退回。
      if (!met[0]) score = Math.min(score, 1);
      // 12 位以上直接顶格:长度是这几条里唯一真正抬高破解成本的。
      if (value.length >= 12 && score >= 3) score = 4;
      meter.setAttribute('data-score', value.length === 0 ? '0' : String(score));
      label.textContent = value.length === 0 ? '口令强度' : '强度:' + LABELS[score];
      tail.textContent = value.length > 0 && score < 4 ? '再长一点会更稳' : '';
    }

    input.addEventListener('input', refresh);
    if (userNameInput) userNameInput.addEventListener('input', refresh);
    refresh();
  });

  /* ---- 复制 sub ------------------------------------------------------------ */
  document.querySelectorAll('[data-copy]').forEach(function (button) {
    button.addEventListener('click', function () {
      var text = button.getAttribute('data-copy');
      var done = function () {
        var original = button.querySelector('span');
        if (!original) return;
        var previous = original.textContent;
        original.textContent = '已复制';
        setTimeout(function () {
          original.textContent = previous;
        }, 1600);
      };
      if (navigator.clipboard) {
        navigator.clipboard.writeText(text).then(done, function () {});
      }
    });
  });

  /* ---- 时间按本地时区显示 ----------------------------------------------------
     服务端只知道 UTC;页面上直接写 UTC 时间,大多数人还得在脑子里换算一次。 */
  document.querySelectorAll('time[datetime]').forEach(function (node) {
    var date = new Date(node.getAttribute('datetime'));
    if (isNaN(date.getTime())) return;
    node.textContent = date.toLocaleString('zh-CN', { year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hour12: false });
  });

  /* ---- 账号中心左侧导航:跟着滚动高亮当前分区 ----------------------------------
     以前用 IntersectionObserver 盯着视口上部那一条带:页面滚到底之后,最后一两个分区
     永远进不了那条带,点了导航也不高亮。现在分两种情况:
       · 点了导航:直接高亮被点的那一项,并"钉住"它,滚动动画途中不改;
         直到用户自己动手滚(滚轮、触摸、按键)才松开。
       · 自己滚:取顶部落在视口上方 30% 以内的最后一个分区;已经滚到底,就是最后一个分区。 */
  var navLinks = Array.prototype.slice.call(document.querySelectorAll('.acct-nav nav a[href^="#"]'));
  var navItems = navLinks
    .map(function (link) {
      return { link: link, section: document.getElementById(link.getAttribute('href').slice(1)) };
    })
    .filter(function (item) {
      return item.section;
    });
  if (navItems.length) {
    var pinned = null;
    var setActive = function (section) {
      navItems.forEach(function (item) {
        item.link.classList.toggle('is-active', item.section === section);
      });
    };
    var sync = function () {
      if (pinned) return;
      var doc = document.documentElement;
      var current = navItems[0].section;
      if (window.innerHeight + window.scrollY >= doc.scrollHeight - 2) {
        current = navItems[navItems.length - 1].section;
      } else {
        var line = window.innerHeight * 0.3;
        navItems.forEach(function (item) {
          if (item.section.getBoundingClientRect().top <= line) current = item.section;
        });
      }
      setActive(current);
    };
    var scheduled = false;
    window.addEventListener(
      'scroll',
      function () {
        if (scheduled) return;
        scheduled = true;
        requestAnimationFrame(function () {
          scheduled = false;
          sync();
        });
      },
      { passive: true }
    );
    ['wheel', 'touchstart', 'keydown', 'mousedown'].forEach(function (type) {
      window.addEventListener(
        type,
        function () {
          pinned = null;
        },
        { passive: true }
      );
    });
    navItems.forEach(function (item) {
      // mousedown/keydown 先松开、click 再钉住:点导航本身不会被当成"用户自己动手滚"。
      item.link.addEventListener('click', function () {
        pinned = item.section;
        setActive(item.section);
      });
    });
    var initial = location.hash
      ? navItems.filter(function (item) {
          return '#' + item.section.id === location.hash;
        })[0]
      : null;
    if (initial) {
      pinned = initial.section;
      setActive(initial.section);
    } else {
      sync();
    }
  }

  /* ---- 危险操作二次确认(移除应用、停用账号、恢复默认) ------------------------ */
  document.querySelectorAll('form[data-confirm]').forEach(function (form) {
    form.addEventListener('submit', function (event) {
      if (!window.confirm(form.getAttribute('data-confirm'))) event.preventDefault();
    });
  });

  /* ---- 头像:在浏览器里居中裁成 256×256 再传 ------------------------------------
     原图动辄几 MB,而头像只会以几十像素显示。先在本地裁好,上传的只有十几 KB,
     服务端的大小与尺寸上限也就基本碰不到。浏览器不支持(或图解不开)时原样上传,
     由服务端给出明确的错误。选好即提交,省掉一次"再点保存"。 */
  document.querySelectorAll('input[type="file"][data-avatar-input]').forEach(function (input) {
    var form = input.form;
    var preview = document.getElementById(input.getAttribute('data-avatar-preview') || '');
    var submit = form ? form.querySelector('[data-avatar-submit]') : null;
    if (!form || !window.createImageBitmap || !window.DataTransfer) return;
    if (submit) submit.hidden = true;

    var send = function () {
      if (typeof form.requestSubmit === 'function') form.requestSubmit(submit || undefined);
      else form.submit();
    };

    input.addEventListener('change', function () {
      var file = input.files && input.files[0];
      if (!file) return;
      createImageBitmap(file).then(
        function (bitmap) {
          var size = 256;
          var side = Math.min(bitmap.width, bitmap.height);
          var canvas = document.createElement('canvas');
          canvas.width = size;
          canvas.height = size;
          canvas
            .getContext('2d')
            .drawImage(bitmap, (bitmap.width - side) / 2, (bitmap.height - side) / 2, side, side, 0, 0, size, size);
          // 不支持编码 WebP 的浏览器会按规范退回 PNG,服务端两种都认。
          canvas.toBlob(
            function (blob) {
              if (!blob) return send();
              var ext = blob.type === 'image/webp' ? 'webp' : blob.type === 'image/jpeg' ? 'jpg' : 'png';
              var transfer = new DataTransfer();
              transfer.items.add(new File([blob], 'avatar.' + ext, { type: blob.type }));
              input.files = transfer.files;
              if (preview) {
                var img = new Image();
                img.alt = '';
                img.src = URL.createObjectURL(blob);
                preview.textContent = '';
                preview.appendChild(img);
              }
              send();
            },
            'image/webp',
            0.9
          );
        },
        function () {
          send();
        }
      );
    });
  });
})();
