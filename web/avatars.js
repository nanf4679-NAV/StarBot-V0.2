'use strict';

(() => {
  const SVG_NS = 'http://www.w3.org/2000/svg';

  const ROLE_ART = {
    lead: {
      bg: '#FCEEE6',
      ring: '#F0CBB8',
      accent: '#C85A28',
      svg: `<svg viewBox="0 0 64 64" fill="none" xmlns="${SVG_NS}" aria-hidden="true">
        <rect width="64" height="64" rx="18" fill="#FCEEE6"/>
        <circle cx="32" cy="35" r="22" fill="#F6DFD1"/>
        <path d="M13 13L26 23L15 33Z" fill="#D4622F"/>
        <path d="M16 17L23 23L17 29Z" fill="#2A2421"/>
        <path d="M51 13L38 23L49 33Z" fill="#D4622F"/>
        <path d="M48 17L41 23L47 29Z" fill="#2A2421"/>
        <path d="M18 54C19 46 25 43 32 43C39 43 45 46 46 54" fill="#1F634C"/>
        <path d="M27 44L32 50L37 44" fill="#E8B44C"/>
        <ellipse cx="32" cy="33" rx="18" ry="15.5" fill="#DF6D39"/>
        <path d="M15 35C18 31 24 31 32 38C40 31 46 31 49 35C47 44 40 48.5 32 48.5C24 48.5 17 44 15 35Z" fill="#FFF8F2"/>
        <ellipse cx="25" cy="31.5" rx="2.3" ry="2.8" fill="#231F1D"/>
        <ellipse cx="39" cy="31.5" rx="2.3" ry="2.8" fill="#231F1D"/>
        <circle cx="25.8" cy="30.5" r="0.8" fill="#FFF"/>
        <circle cx="39.8" cy="30.5" r="0.8" fill="#FFF"/>
        <ellipse cx="32" cy="38" rx="3" ry="2.2" fill="#231F1D"/>
        <path d="M29.2 41.5Q32 43.6 34.8 41.5" stroke="#5A3928" stroke-width="1.8" stroke-linecap="round"/>
      </svg>`,
    },
    pal: {
      bg: '#E4F5F3',
      ring: '#B6E1DC',
      accent: '#1B7A7E',
      svg: `<svg class="pal-illo" viewBox="0 0 64 64" fill="none" xmlns="${SVG_NS}" aria-hidden="true">
        <rect width="64" height="64" rx="18" fill="#E4F5F3"/>
        <circle cx="32" cy="34" r="22" fill="#CFECE9"/>
        <g class="pal-svg-body">
          <g class="pal-svg-ears">
            <path d="M9 30C8 23 14 20 18 25C16 31 12 34 9 30Z" fill="#26878B"/>
            <path d="M55 30C56 23 50 20 46 25C48 31 52 34 55 30Z" fill="#26878B"/>
          </g>
          <path d="M28 13C30 9 35 9 36 14C34 16 30 16 28 13Z" fill="#38A3A5"/>
          <rect x="14" y="15" width="36" height="35" rx="17.5" fill="#2F9699"/>
          <rect x="17.5" y="21" width="29" height="25.5" rx="13.5" fill="#F4FCFB"/>
          <ellipse cx="22.5" cy="36" rx="3" ry="1.8" fill="#F5A89A" opacity="0.65"/>
          <ellipse cx="41.5" cy="36" rx="3" ry="1.8" fill="#F5A89A" opacity="0.65"/>
          <g class="pal-svg-eyes">
            <rect x="23.5" y="29" width="4" height="5.6" rx="2" fill="#183335"/>
            <rect x="36.5" y="29" width="4" height="5.6" rx="2" fill="#183335"/>
            <circle cx="24.8" cy="30.5" r="0.9" fill="#FFF"/>
            <circle cx="37.8" cy="30.5" r="0.9" fill="#FFF"/>
          </g>
          <path class="pal-svg-mouth" d="M28.8 37.2Q32 40 35.2 37.2" stroke="#1E5A5D" stroke-width="2" stroke-linecap="round"/>
          <path d="M22 50C25 46.5 39 46.5 42 50" stroke="#1E6F73" stroke-width="3" stroke-linecap="round"/>
        </g>
      </svg>`,
    },
    research: {
      bg: '#F7EFE2',
      ring: '#E3CFAF',
      accent: '#8B5A2B',
      svg: `<svg viewBox="0 0 64 64" fill="none" xmlns="${SVG_NS}" aria-hidden="true">
        <rect width="64" height="64" rx="18" fill="#F7EFE2"/>
        <circle cx="32" cy="35" r="21" fill="#EDE0CA"/>
        <ellipse cx="32" cy="35" rx="17.5" ry="18" fill="#8E5B32"/>
        <path d="M16 19L25 24L19 28Z" fill="#6E4320"/>
        <path d="M48 19L39 24L45 28Z" fill="#6E4320"/>
        <circle cx="25" cy="32" r="7.5" fill="#FFF9F0"/>
        <circle cx="39" cy="32" r="7.5" fill="#FFF9F0"/>
        <path d="M24 43C27 40 37 40 40 43C39 49 35 52 32 52C29 52 25 49 24 43Z" fill="#F2DEC2"/>
        <circle cx="25" cy="32" r="7.2" stroke="#C88A36" stroke-width="2"/>
        <circle cx="39" cy="32" r="7.2" stroke="#C88A36" stroke-width="2"/>
        <line x1="32" y1="31.5" x2="32.2" y2="31.5" stroke="#C88A36" stroke-width="2.4" stroke-linecap="round"/>
        <circle cx="25" cy="32" r="2.5" fill="#231D18"/>
        <circle cx="39" cy="32" r="2.5" fill="#231D18"/>
        <circle cx="25.8" cy="31.1" r="0.8" fill="#FFF"/>
        <circle cx="39.8" cy="31.1" r="0.8" fill="#FFF"/>
        <path d="M29.5 37.5L32 41.5L34.5 37.5Z" fill="#D98B2B"/>
      </svg>`,
    },
    builder: {
      bg: '#F3ECE4',
      ring: '#DBC9B6',
      accent: '#6E4726',
      svg: `<svg viewBox="0 0 64 64" fill="none" xmlns="${SVG_NS}" aria-hidden="true">
        <rect width="64" height="64" rx="18" fill="#F3ECE4"/>
        <circle cx="18.5" cy="20.5" r="6.2" fill="#784B2A"/>
        <circle cx="18.5" cy="20.5" r="3.2" fill="#C99B74"/>
        <circle cx="45.5" cy="20.5" r="6.2" fill="#784B2A"/>
        <circle cx="45.5" cy="20.5" r="3.2" fill="#C99B74"/>
        <ellipse cx="32" cy="35.5" rx="18" ry="16.5" fill="#7E4F2D"/>
        <path d="M18 23C21 16 43 16 46 23L49 25H15L18 23Z" fill="#25664E"/>
        <rect x="28" y="18.5" width="8" height="3" rx="1.5" fill="#DCECE4"/>
        <ellipse cx="32" cy="39.5" rx="8.5" ry="7" fill="#F2DEC9"/>
        <circle cx="24.5" cy="32" r="2.3" fill="#211A15"/>
        <circle cx="39.5" cy="32" r="2.3" fill="#211A15"/>
        <ellipse cx="32" cy="37" rx="3.2" ry="2.3" fill="#2A1E17"/>
        <path d="M29 41.2Q32 43.2 35 41.2" stroke="#4D3220" stroke-width="1.8" stroke-linecap="round"/>
      </svg>`,
    },
    verifier: {
      bg: '#EBF2EE',
      ring: '#C6D9CE',
      accent: '#23634B',
      svg: `<svg viewBox="0 0 64 64" fill="none" xmlns="${SVG_NS}" aria-hidden="true">
        <rect width="64" height="64" rx="18" fill="#EBF2EE"/>
        <circle cx="18.5" cy="20" r="6" fill="#232B28"/>
        <circle cx="45.5" cy="20" r="6" fill="#232B28"/>
        <ellipse cx="32" cy="35" rx="18" ry="16.5" fill="#FFFFFF" stroke="#D7E0DA" stroke-width="1.5"/>
        <ellipse cx="24.2" cy="33" rx="5" ry="4.2" transform="rotate(-14 24.2 33)" fill="#232B28"/>
        <ellipse cx="39.8" cy="33" rx="5" ry="4.2" transform="rotate(14 39.8 33)" fill="#232B28"/>
        <circle cx="24.6" cy="32.6" r="1.8" fill="#FFF"/>
        <circle cx="39.4" cy="32.6" r="1.8" fill="#FFF"/>
        <circle cx="39.8" cy="33" r="6.8" stroke="#288060" stroke-width="1.9"/>
        <ellipse cx="32" cy="38.5" rx="2.8" ry="2" fill="#232B28"/>
        <path d="M29.2 42.2Q32 44 34.8 42.2" stroke="#232B28" stroke-width="1.7" stroke-linecap="round"/>
        <path d="M22 51C25 47.5 39 47.5 42 51" stroke="#288060" stroke-width="3" stroke-linecap="round"/>
      </svg>`,
    },
    planner: {
      bg: '#EAEFF5',
      ring: '#C5D2E2',
      accent: '#2F4D6E',
      svg: `<svg viewBox="0 0 64 64" fill="none" xmlns="${SVG_NS}" aria-hidden="true">
        <rect width="64" height="64" rx="18" fill="#EAEFF5"/>
        <ellipse cx="32" cy="35" rx="17" ry="18.5" fill="#2A394A"/>
        <path d="M20 33C20 25 25 22 29 26L32 29L35 26C39 22 44 25 44 33C44 44 39 50 32 50C25 50 20 44 20 33Z" fill="#FFFFFF"/>
        <circle cx="25.5" cy="31.5" r="2.2" fill="#1C2632"/>
        <circle cx="38.5" cy="31.5" r="2.2" fill="#1C2632"/>
        <path d="M28 35.5L32 39.5L36 35.5Q32 34 28 35.5Z" fill="#E58B2E"/>
        <path d="M26 47L32 49.5L26 52Z" fill="#C96432"/>
        <path d="M38 47L32 49.5L38 52Z" fill="#C96432"/>
        <circle cx="32" cy="49.5" r="1.8" fill="#F0B44C"/>
      </svg>`,
    },
    writer: {
      bg: '#FCF1E3',
      ring: '#EED2B0',
      accent: '#B86725',
      svg: `<svg viewBox="0 0 64 64" fill="none" xmlns="${SVG_NS}" aria-hidden="true">
        <rect width="64" height="64" rx="18" fill="#FCF1E3"/>
        <path d="M15 15L26 22L16 32Z" fill="#E39242"/>
        <path d="M17.5 18.5L23.5 22.5L18 28Z" fill="#F8C8B8"/>
        <path d="M49 15L38 22L48 32Z" fill="#E39242"/>
        <path d="M46.5 18.5L40.5 22.5L46 28Z" fill="#F8C8B8"/>
        <ellipse cx="32" cy="35" rx="17.5" ry="15" fill="#E89A49"/>
        <path d="M29 21V25M32 20V25M35 21V25" stroke="#B5651D" stroke-width="1.8" stroke-linecap="round"/>
        <ellipse cx="32" cy="39" rx="11" ry="8.5" fill="#FFF9F2"/>
        <circle cx="25" cy="33" r="2.3" fill="#2A211B"/>
        <circle cx="39" cy="33" r="2.3" fill="#2A211B"/>
        <path d="M30.2 37L32 39L33.8 37Z" fill="#D97264"/>
        <path d="M28.5 40.5Q32 42.6 35.5 40.5" stroke="#6E472B" stroke-width="1.6" stroke-linecap="round"/>
        <path d="M13 35H19M13 38.5H19M45 35H51M45 38.5H51" stroke="#B57B4C" stroke-width="1.3" stroke-linecap="round"/>
        <path d="M23 49.5H41" stroke="#22664F" stroke-width="3" stroke-linecap="round"/>
        <circle cx="32" cy="50" r="2.4" fill="#E5AE47"/>
      </svg>`,
    },
    companion: {
      bg: '#FAF0EE',
      ring: '#EACACA',
      accent: '#A8565E',
      svg: `<svg viewBox="0 0 64 64" fill="none" xmlns="${SVG_NS}" aria-hidden="true">
        <rect width="64" height="64" rx="18" fill="#FAF0EE"/>
        <rect x="20" y="9" width="8.5" height="20" rx="4.2" transform="rotate(-6 20 9)" fill="#FFFDFB" stroke="#E5D6D2" stroke-width="1.4"/>
        <rect x="22.3" y="12.5" width="4" height="13" rx="2" transform="rotate(-6 22.3 12.5)" fill="#F3C4C2"/>
        <rect x="35.5" y="9" width="8.5" height="20" rx="4.2" transform="rotate(6 35.5 9)" fill="#FFFDFB" stroke="#E5D6D2" stroke-width="1.4"/>
        <rect x="37.7" y="12.5" width="4" height="13" rx="2" transform="rotate(6 37.7 12.5)" fill="#F3C4C2"/>
        <ellipse cx="32" cy="38" rx="16.5" ry="14.5" fill="#FFFDFB" stroke="#E5D6D2" stroke-width="1.4"/>
        <ellipse cx="22.5" cy="39.5" rx="3" ry="1.8" fill="#F5B8B6" opacity="0.75"/>
        <ellipse cx="41.5" cy="39.5" rx="3" ry="1.8" fill="#F5B8B6" opacity="0.75"/>
        <circle cx="25.5" cy="35.5" r="2.2" fill="#2D2424"/>
        <circle cx="38.5" cy="35.5" r="2.2" fill="#2D2424"/>
        <ellipse cx="32" cy="39" rx="2.1" ry="1.5" fill="#E28888"/>
        <path d="M29.2 42Q32 44.2 34.8 42" stroke="#6E4E4E" stroke-width="1.6" stroke-linecap="round"/>
      </svg>`,
    },
    companion2: {
      bg: '#FBF3E2',
      ring: '#E8D3A7',
      accent: '#9E6B24',
      svg: `<svg viewBox="0 0 64 64" fill="none" xmlns="${SVG_NS}" aria-hidden="true">
        <rect width="64" height="64" rx="18" fill="#FBF3E2"/>
        <path d="M12 27C11 19 18 17 22 22L20 37C15 37 12.5 33 12 27Z" fill="#B57432"/>
        <path d="M52 27C53 19 46 17 42 22L44 37C49 37 51.5 33 52 27Z" fill="#B57432"/>
        <ellipse cx="32" cy="35.5" rx="16" ry="15" fill="#E5AA63"/>
        <ellipse cx="26" cy="32" rx="4.8" ry="5.5" fill="#CA8942" opacity="0.45"/>
        <ellipse cx="32" cy="40.5" rx="8.5" ry="6.8" fill="#FFF9EF"/>
        <circle cx="25.5" cy="33" r="2.3" fill="#261E17"/>
        <circle cx="38.5" cy="33" r="2.3" fill="#261E17"/>
        <circle cx="26.3" cy="32.1" r="0.8" fill="#FFF"/>
        <circle cx="39.3" cy="32.1" r="0.8" fill="#FFF"/>
        <ellipse cx="32" cy="38" rx="3" ry="2.2" fill="#2B2017"/>
        <path d="M29 42Q32 44.4 35 42" stroke="#5C3E22" stroke-width="1.8" stroke-linecap="round"/>
      </svg>`,
    },
  };

  const FACE_TO_KEY = {
    '🦊': 'lead',
    '🐬': 'pal',
    '🦉': 'research',
    '🐻': 'builder',
    '🐼': 'verifier',
    '🐧': 'planner',
    '🐱': 'writer',
    '🐰': 'companion',
    '🐶': 'companion2',
  };

  const CUSTOM_TONES = [
    {bg: '#EAEFE9', ring: '#C5D6C3', text: '#2A593E'},
    {bg: '#F7EDE4', ring: '#E5C9B1', text: '#874B24'},
    {bg: '#E6F1F4', ring: '#BDD8E0', text: '#215F70'},
    {bg: '#F5EFE0', ring: '#DFCE9F', text: '#735818'},
    {bg: '#F4EAE9', ring: '#DFC3C0', text: '#7E3E39'},
  ];

  function artKeyFor(role) {
    if (!role) return null;
    if (role.id === 'pal') return 'pal';
    if (role.avatar && FACE_TO_KEY[role.avatar]) return FACE_TO_KEY[role.avatar];
    if (!role.avatar && ROLE_ART[role.id]) return role.id;
    return null;
  }

  function renderPortrait(target, role, fallbackEmoji = '🙂') {
    const key = typeof role === 'string' ? role : artKeyFor(role);
    const preset = key ? ROLE_ART[key] : null;
    if (preset) {
      target.innerHTML = preset.svg;
      target.classList.add('has-portrait');
      target.style.setProperty('--avatar-fill', preset.bg);
      target.style.setProperty('--avatar-line', preset.ring);
      target.style.setProperty('--avatar-text', preset.accent);
      return target;
    }
    target.classList.remove('has-portrait');
    const idText = (typeof role === 'object' && role?.id) ? role.id : fallbackEmoji;
    const hash = [...String(idText)].reduce((acc, ch) => (acc * 31 + ch.charCodeAt(0)) >>> 0, 0);
    const palette = CUSTOM_TONES[hash % CUSTOM_TONES.length];
    target.style.setProperty('--avatar-fill', palette.bg);
    target.style.setProperty('--avatar-line', palette.ring);
    target.style.setProperty('--avatar-text', palette.text);
    const span = document.createElement('span');
    span.className = 'avatar-glyph';
    span.textContent = fallbackEmoji;
    target.replaceChildren(span);
    return target;
  }

  function mountPalMascot() {
    const slot = document.querySelector('#pal-wake .pal-character');
    if (slot) slot.innerHTML = ROLE_ART.pal.svg;
    const voiceBadge = document.querySelector('.voice-profile > span');
    if (voiceBadge) {
      voiceBadge.innerHTML = ROLE_ART.pal.svg;
      voiceBadge.classList.add('voice-avatar-ring');
    }
  }

  window.AgyAvatars = {
    ROLE_ART,
    FACE_TO_KEY,
    artKeyFor,
    renderPortrait,
    mountPalMascot,
  };

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', mountPalMascot, {once: true});
  } else {
    mountPalMascot();
  }
})();
