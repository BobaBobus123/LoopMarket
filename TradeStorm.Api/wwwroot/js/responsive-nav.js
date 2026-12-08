
    // ==========================================
    // 🛡️ БЕЗПЕЧНІ ХЕЛПЕРИ ДЛЯ URL, РЕДІРЕКТІВ ТА ЕКРАНУВАННЯ
    // ==========================================
    window.loopEscapeHtml = function(str) {
        return String(str == null ? '' : str)
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;')
            .replace(/'/g, '&#39;');
    };

    window.loopSafeUrl = function(url, fallback = '#') {
        if (!url || typeof url !== 'string') return fallback;
        const trimmed = url.trim();
        if (!trimmed) return fallback;
        // Дозволяємо лише відносні внутрішні шляхи (один слеш, без //)
        if (trimmed.startsWith('/') && !trimmed.startsWith('//')) {
            return trimmed;
        }
        try {
            const parsed = new URL(trimmed, window.location.origin);
            if (parsed.protocol === 'https:' || parsed.protocol === 'http:') {
                return parsed.href;
            }
        } catch (e) {}
        return fallback;
    };

    window.loopSafeImageUrl = function(url, fallback = '') {
        if (!url || typeof url !== 'string') return fallback;
        const trimmed = url.trim();
        if (!trimmed) return fallback;
        if (/^data:image\/(jpeg|jpg|png|webp|gif);base64,[^<>"'`\s]+$/i.test(trimmed)) {
            return trimmed;
        }
        return window.loopSafeUrl(trimmed, fallback);
    };

    window.loopSafeRedirectPath = function(redirectPath, fallback = '/login.html') {
        if (!redirectPath || typeof redirectPath !== 'string') return fallback;
        const trimmed = redirectPath.trim();
        if (trimmed.startsWith('/') && !trimmed.startsWith('//') && !trimmed.startsWith('/\\')) {
            return trimmed;
        }
        return fallback;
    };

    // ==========================================
    // 🚪 НАДІЙНИЙ ПОВНИЙ ВИХІД З АКАУНТА (БЕЗ ЗАЛИШКУ ПРОФІЛЮ)
    // ==========================================
    window.performLoopLogout = async function(redirectPath = '/login.html') {
        document.cookie = "loop_admin_session=; path=/; expires=Thu, 01 Jan 1970 00:00:00 GMT";
        const currentToken = localStorage.getItem('loopToken') || localStorage.getItem('token');
        const refreshToken = localStorage.getItem('loopRefreshToken');

        try {
            await fetch('/api/users/revoke', {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json',
                    ...(currentToken ? { 'Authorization': 'Bearer ' + currentToken } : {})
                },
                body: JSON.stringify({ refreshToken: refreshToken || '' })
            });
        } catch (e) {}

        // Повне видалення ВСІХ персональних ключів користувача
        const keysToClear = [
            'loopToken', 'token', 'loopRefreshToken', 'loopUserRole',
            'user', 'loopUser', 'loopUserAvatar', 'loopIsPremium',
            'loopPremiumPlan', 'loop_create_draft', 'loopSearchHistory'
        ];
        keysToClear.forEach(k => localStorage.removeItem(k));
        try {
            const dynamicKeys = [];
            for (let i = 0; i < localStorage.length; i++) {
                const k = localStorage.key(i);
                if (k && (k.startsWith('userAvatar_') || k.startsWith('loop_user_'))) {
                    dynamicKeys.push(k);
                }
            }
            dynamicKeys.forEach(k => localStorage.removeItem(k));
        } catch (e) {}

        document.querySelectorAll('.loop-logo-sub-badge').forEach(el => el.remove());
        sessionStorage.clear();

        // Безпечне перенаправлення (тільки внутрішній відносний шлях)
        window.location.href = window.loopSafeRedirectPath(redirectPath, '/login.html');
    };
/**
 * LoopMarket Responsive Navigation & Mobile Experience System
 * Supports all viewports: Mobile S/M/L, Tablet, Laptop, Desktop, 2K/4K
 */

(function () {
    'use strict';

    function decodeJwtPayload(token) {
        if (!token || typeof token !== 'string' || !token.includes('.')) return null;
        try {
            const base64Url = token.split('.')[1];
            if (!base64Url) return null;
            const base64 = base64Url.replace(/-/g, '+').replace(/_/g, '/');
            const padded = base64 + '='.repeat((4 - (base64.length % 4)) % 4);
            const jsonPayload = decodeURIComponent(
                atob(padded).split('').map(c => '%' + ('00' + c.charCodeAt(0).toString(16)).slice(-2)).join('')
            );
            return JSON.parse(jsonPayload);
        } catch (e) {
            return null;
        }
    }

    function escapeNavHtml(str) {
        return String(str || '')
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;')
            .replace(/'/g, '&#39;');
    }

    function resolveLoopAccount() {
        const token = localStorage.getItem('loopToken') || localStorage.getItem('token');
        let storedUser = null;
        try {
            const userJson = localStorage.getItem('loopUser') || localStorage.getItem('user');
            if (userJson) storedUser = JSON.parse(userJson);
        } catch (e) {}

        const claims = token ? decodeJwtPayload(token) : null;
        const roleClaim = claims?.role || claims?.["http://schemas.microsoft.com/ws/2008/06/identity/claims/role"];
        const isAdmin = roleClaim === 'Admin';

        const id = claims?.["http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier"]
            || claims?.sub
            || claims?.nameid
            || claims?.id
            || storedUser?.id
            || null;

        const fullNameFromStored = storedUser
            ? `${storedUser.firstName || ''} ${storedUser.lastName || ''}`.trim()
            : '';
        const name = claims?.["http://schemas.xmlsoap.org/ws/2005/05/identity/claims/name"]
            || claims?.name
            || claims?.unique_name
            || fullNameFromStored
            || (token ? 'Користувач' : '');

        const email = claims?.["http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress"]
            || claims?.email
            || storedUser?.email
            || '';

        const avatarUrl = localStorage.getItem('loopUserAvatar')
            || (id ? localStorage.getItem(`userAvatar_${id}`) : null)
            || storedUser?.avatarUrl
            || '';

        return { token, isAdmin, id, name, email, avatarUrl, storedUser };
    }

    function renderUnifiedDrawerUserCard() {
        const container = document.getElementById('drawerUserCard');
        const logoutBtn = document.getElementById('drawerLogoutBtn');
        const footer = document.getElementById('drawerFooter') || logoutBtn?.closest('.drawer-footer');
        if (!container) return;

        const acc = resolveLoopAccount();
        if (acc.token) {
            const safeName = escapeNavHtml(acc.name || 'Користувач');
            const safeEmail = escapeNavHtml(acc.email || 'Авторизований акаунт');
            const initial = escapeNavHtml((acc.name || 'К').trim().charAt(0).toUpperCase() || 'К');
            const safeAvatar = acc.avatarUrl ? escapeNavHtml(acc.avatarUrl.trim()) : '';

            container.innerHTML = `
                <div style="display: flex; align-items: center; gap: 12px;">
                    ${safeAvatar ? `
                        <img src="${safeAvatar}" alt="${safeName}" style="width: 44px; height: 44px; border-radius: 50%; object-fit: cover; border: 2px solid #10b981; flex-shrink: 0;">
                    ` : `
                        <div style="width: 44px; height: 44px; border-radius: 50%; background: linear-gradient(135deg, #10b981 0%, #059669 100%); color: white; display: flex; align-items: center; justify-content: center; font-weight: 800; font-size: 1.1rem; flex-shrink: 0;">
                            ${initial}
                        </div>
                    `}
                    <div style="min-width: 0;">
                        <div style="font-weight: 800; font-size: 0.95rem; color: var(--text-main); white-space: nowrap; overflow: hidden; text-overflow: ellipsis;">${safeName}</div>
                        <div style="font-size: 0.78rem; color: var(--text-muted); white-space: nowrap; overflow: hidden; text-overflow: ellipsis;">${safeEmail}</div>
                    </div>
                </div>
            `;
            if (logoutBtn) logoutBtn.style.display = 'flex';
            if (footer) footer.style.display = 'flex';
        } else {
            container.innerHTML = `
                <div style="font-size: 0.85rem; color: var(--text-muted); margin-bottom: 10px;">Вхід у ваш профіль:</div>
                <div style="display: flex; gap: 8px;">
                    <a href="/login.html" class="btn-primary" style="flex: 1; text-decoration: none; text-align: center; padding: 9px 12px; font-size: 0.86rem; border-radius: 10px;">Вхід</a>
                    <a href="/login.html?tab=register" class="btn-primary" style="flex: 1; text-decoration: none; text-align: center; padding: 9px 12px; font-size: 0.86rem; border-radius: 10px; background: transparent; color: var(--primary-light); border: 1.5px solid var(--border-color);">Реєстрація</a>
                </div>
            `;
            if (logoutBtn) logoutBtn.style.display = 'none';
            if (footer) footer.style.display = 'none';
        }
    }

    function updateDrawerActiveState(drawer) {
        if (!drawer) return;
        const currentPath = window.location.pathname.toLowerCase();
        const navServActive = document.getElementById('navServices')?.classList.contains('active');
        const isServiceNav = Boolean(navServActive || window.location.hash === '#services' || window.location.search.includes('type=service'));
        const isHomeRoute = currentPath === '/index.html' || currentPath === '/' || currentPath === '';

        const activeMap = {
            home: isHomeRoute && !isServiceNav,
            create: currentPath.includes('create'),
            messages: currentPath.includes('messages'),
            services: isHomeRoute && isServiceNav,
            safety: currentPath.includes('safety'),
            about: currentPath.includes('about'),
            profile: currentPath.includes('profile'),
            admin: currentPath.includes('admin')
        };

        drawer.querySelectorAll('.drawer-link[data-drawer-nav]').forEach(link => {
            const key = link.getAttribute('data-drawer-nav');
            link.classList.toggle('active', Boolean(activeMap[key]));
        });
    }

    function syncUnifiedDrawer(drawer, account) {
        if (!drawer) return;
        const existingBadge = drawer.querySelector('#drawerChatBadge');
        const prevBadgeText = existingBadge ? existingBadge.textContent : '0';
        const prevBadgeDisplay = existingBadge ? existingBadge.style.display : 'none';

        drawer.innerHTML = `
            <div class="drawer-header">
                <a href="/index.html" class="logo" style="font-size: 1.2rem; text-decoration: none;">
                    <div class="logo-circle" style="width: 32px; height: 32px; min-width: 32px; min-height: 32px; font-size: 1rem;">L</div>
                    <span style="color: var(--text-main);">Loop<span style="color: #10b981;">Market</span></span>
                </a>
                <button type="button" class="btn-drawer-close" id="mobileDrawerCloseBtn" aria-label="Закрити"><svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round"><path d="M18 6 6 18M6 6l12 12"/></svg></button>
            </div>

            <div class="drawer-user-card" id="drawerUserCard"></div>

            <nav class="drawer-links">
                <a href="/index.html" class="drawer-link" data-drawer-nav="home">
                    <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><path d="m3 9 9-7 9 7v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/></svg>
                    <span>Головна</span>
                </a>
                <a href="/create.html" class="drawer-link drawer-sell-link" data-drawer-nav="create">
                    <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5"><line x1="12" y1="5" x2="12" y2="19"/><line x1="5" y1="12" x2="19" y2="12"/></svg>
                    <span>Подати оголошення</span>
                </a>
                <a href="/messages.html" class="drawer-link" id="drawerChatLink" data-drawer-nav="messages">
                    <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z"/></svg>
                    <span>Повідомлення (Чат)</span>
                    <span class="badge-count" id="drawerChatBadge" style="display: none; margin-left: auto;">0</span>
                </a>
                <a href="/index.html#services" class="drawer-link" data-drawer-nav="services">
                    <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><path d="M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94l-3.76 3.76z"/></svg>
                    <span>Послуги та сервіси</span>
                </a>
                <a href="/safety.html" class="drawer-link" data-drawer-nav="safety">
                    <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/></svg>
                    <span>Правила безпеки</span>
                </a>
                <a href="/about.html" class="drawer-link" data-drawer-nav="about">
                    <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><circle cx="12" cy="12" r="10"/><line x1="12" x2="12" y1="16" y2="12"/><line x1="12" x2="12.01" y1="8" y2="8"/></svg>
                    <span>Про маркетплейс</span>
                </a>
                <a href="/profile.html" class="drawer-link" id="drawerProfileLink" data-drawer-nav="profile">
                    <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><path d="M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2"/><circle cx="12" cy="7" r="4"/></svg>
                    <span>Особистий кабінет</span>
                </a>
                ${account.isAdmin ? `
                <a href="/admin.html" class="drawer-link drawer-admin-link" data-drawer-nav="admin">
                    <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/></svg>
                    <span>Панель оператора</span>
                </a>
                ` : ''}
            </nav>

            <div class="drawer-footer" id="drawerFooter">
                <button type="button" class="btn-drawer-logout" id="drawerLogoutBtn" style="display: none;">
                    <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4"/><polyline points="16 17 21 12 16 7"/><line x1="21" x2="9" y1="12" y2="12"/></svg>
                    <span>Вийти з акаунта</span>
                </button>
            </div>
        `;

        const newBadge = drawer.querySelector('#drawerChatBadge');
        if (newBadge && existingBadge) {
            newBadge.textContent = prevBadgeText;
            newBadge.style.display = prevBadgeDisplay || 'none';
        }

        drawer.querySelector('#mobileDrawerCloseBtn')?.addEventListener('click', closeMobileDrawer);
        drawer.querySelector('#drawerLogoutBtn')?.addEventListener('click', async () => {
            closeMobileDrawer();
            if (typeof window.showLogoutModal === 'function') {
                window.showLogoutModal();
            } else {
                await window.performLoopLogout('/login.html');
            }
        });

        drawer.querySelectorAll('.drawer-link').forEach(link => {
            link.addEventListener('click', (e) => {
                const nav = link.getAttribute('data-drawer-nav');
                const pathNow = window.location.pathname.toLowerCase();
                if (typeof window.setCatalogMode === 'function' && (pathNow === '/index.html' || pathNow === '/' || pathNow === '')) {
                    if (nav === 'services') {
                        window.setCatalogMode('services', e);
                    } else if (nav === 'home') {
                        window.setCatalogMode('all', e);
                    }
                }
                closeMobileDrawer();
            });
        });

        window.renderDrawerUserInfo = renderUnifiedDrawerUserCard;
        renderUnifiedDrawerUserCard();
        updateDrawerActiveState(drawer);
    }

    function isHomeRoutePath() {
        const p = window.location.pathname.toLowerCase();
        return Boolean(
            document.body?.classList.contains('loop-home-page') ||
            p === '/' ||
            p === '' ||
            p.endsWith('/index.html')
        );
    }

    function isNonStorefrontRoute() {
        const p = window.location.pathname.toLowerCase();
        return p.includes('admin') || p.includes('login') || p.includes('404') || p.includes('privacy');
    }

    function syncSkyscraperTopOffset() {
        const header = document.querySelector('header, .admin-header');
        let topPx = 16;
        if (header) {
            const rect = header.getBoundingClientRect();
            topPx = Math.max(14, Math.round(Math.max(0, rect.bottom) + 12));
        }
        document.documentElement.style.setProperty('--loop-ad-top', topPx + 'px');
    }

    let _loopSkyscraperSyncBound = false;
    function bindSkyscraperTopSync() {
        syncSkyscraperTopOffset();
        if (_loopSkyscraperSyncBound) return;
        _loopSkyscraperSyncBound = true;
        let rafPending = false;
        const scheduleSync = () => {
            if (rafPending) return;
            rafPending = true;
            requestAnimationFrame(() => {
                rafPending = false;
                syncSkyscraperTopOffset();
            });
        };
        window.addEventListener('resize', scheduleSync, { passive: true });
        window.addEventListener('scroll', scheduleSync, { passive: true });
    }

    function initResponsiveNav() {
        if (isHomeRoutePath() && document.body) {
            document.body.classList.add('loop-home-page');
        }
        const header = document.querySelector('header');
        const currentPath = window.location.pathname.toLowerCase();
        if (
            !header ||
            header.classList.contains('admin-header') ||
            header.classList.contains('header-simple') ||
            isNonStorefrontRoute()
        ) {
            return;
        }
        const account = resolveLoopAccount();
        const token = account.token;
        const user = account.storedUser;
        const savedLocalAvatar = account.avatarUrl;
        const isAdmin = account.isAdmin;

        // 1. Ensure Header Content has Mobile Hamburger
        let headerContent = header.querySelector('.header-content');
        if (!headerContent) {
            headerContent = header;
        }

        let navActions = header.querySelector('.nav-actions') || header.querySelector('.header-right');

        if (navActions && isAdmin && !document.getElementById('adminPanelNavBtn')) {
            const adminLink = document.createElement('a');
            adminLink.id = 'adminPanelNavBtn'; adminLink.className = 'admin-panel-nav-btn';
            adminLink.href = '/admin.html';
            adminLink.style.cssText = 'background: rgba(37,99,235,0.12); color: #2563eb; border: 1.5px solid rgba(37,99,235,0.35); padding: 6px 12px; border-radius: 10px; font-weight: 700; font-size: 0.85rem; text-decoration: none; display: inline-flex; align-items: center; gap: 6px; transition: 0.2s;';
            adminLink.innerHTML = '<svg class="loop-svg-icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/></svg><span>Панель оператора</span>';
            navActions.prepend(adminLink);
        }

        const existingMenuBtn = document.getElementById('mobileMenuBtn') || document.querySelector('.mobile-menu-btn');
        if (!existingMenuBtn && navActions) {
            const menuBtn = document.createElement('button');
            menuBtn.id = 'mobileMenuBtn';
            menuBtn.type = 'button';
            menuBtn.className = 'btn-mobile-menu-toggle mobile-menu-btn';
            menuBtn.setAttribute('aria-label', 'Меню навігації');
            menuBtn.innerHTML = `
                <svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.3" stroke-linecap="round" stroke-linejoin="round">
                    <line x1="4" y1="6" x2="20" y2="6"></line>
                    <line x1="4" y1="12" x2="20" y2="12"></line>
                    <line x1="4" y1="18" x2="20" y2="18"></line>
                </svg>
            `;
            navActions.appendChild(menuBtn);
        }

        // 2. Build or unify Slide-out Mobile Navigation Drawer & Overlay across all pages
        let drawer = document.getElementById('mobileNavDrawer');
        if (!drawer) {
            const overlay = document.createElement('div');
            overlay.id = 'mobileNavOverlay';
            overlay.className = 'mobile-nav-overlay';
            overlay.addEventListener('click', closeMobileDrawer);
            document.body.appendChild(overlay);

            drawer = document.createElement('aside');
            drawer.id = 'mobileNavDrawer';
            drawer.className = 'mobile-nav-drawer';
            document.body.appendChild(drawer);
        }
        syncUnifiedDrawer(drawer, account);

        // 3. Inject App-like Mobile Bottom Navigation Bar (< 768px) across all storefront pages incl. messages.html
        if (!document.getElementById('mobileBottomBar') && !document.getElementById('mobileBottomAppBar')) {
            const bottomBar = document.createElement('nav');
            bottomBar.id = 'mobileBottomBar';
            bottomBar.className = 'mobile-bottom-bar';
            bottomBar.setAttribute('aria-label', 'Мобільна навігація');

            const isHome = currentPath === '/index.html' || currentPath === '/' || currentPath === '';
            const isServices = window.location.hash.includes('services') || window.location.search.includes('service');
            const isChat = currentPath.includes('messages');
            const isProfile = currentPath.includes('profile');
            const isCreate = currentPath.includes('create');

            bottomBar.innerHTML = `
                <div class="mobile-bottom-bar-inner">
                    <a href="/index.html" class="bottom-bar-item ${isHome && !isServices ? 'active' : ''}">
                        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><path d="m3 9 9-7 9 7v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/></svg>
                        <span>Каталог</span>
                    </a>
                    <a href="/index.html#services" class="bottom-bar-item ${isServices ? 'active' : ''}">
                        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><path d="M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94l-3.76 3.76z"/></svg>
                        <span>Послуги</span>
                    </a>
                    <a href="/create.html" class="bottom-bar-item create-fab ${isCreate ? 'active' : ''}">
                        <div class="fab-circle">
                            <svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.8"><path d="M12 5v14M5 12h14"/></svg>
                        </div>
                        <span>Додати</span>
                    </a>
                    <a href="/messages.html" class="bottom-bar-item ${isChat ? 'active' : ''}">
                        <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z"/></svg>
                        <span>Чат</span>
                    </a>
                    <a href="${token ? '/profile.html' : '/login.html'}" class="bottom-bar-item ${isProfile ? 'active' : ''}" id="bnavProfile">
                        ${(() => {
                            const safeAv = window.loopSafeImageUrl((typeof savedLocalAvatar !== 'undefined' && savedLocalAvatar) || user?.avatarUrl, '');
                            return safeAv
                                ? `<img src="${escapeNavHtml(safeAv)}" class="bottom-nav-avatar" style="width: 22px; height: 22px; border-radius: 50%; object-fit: cover; border: 1.5px solid #10b981; margin-bottom: 2px; display: block;" alt="Avatar">`
                                : `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><path d="M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2"/><circle cx="12" cy="7" r="4"/></svg>`;
                        })()}
                        <span>Профіль</span>
                    </a>
                </div>
            `;
            document.body.appendChild(bottomBar);

            if (document.body.classList.contains('has-sticky-bar')) {
                bottomBar.style.display = 'none';
            }
        }

        // 4. Mobile Filters Collapsible Toggle for index.html
        
        // Sync user avatar with top header navigation icon
        function syncNavProfileAvatar(avatarUrl) {
            const navProf = document.getElementById('navProfileLink');
            if (!navProf) return;
            const existingImg = navProf.querySelector('.nav-profile-avatar');
            if (avatarUrl && typeof avatarUrl === 'string' && avatarUrl.trim()) {
                if (existingImg) {
                    existingImg.src = avatarUrl.trim();
                } else {
                    const img = document.createElement('img');
                    img.className = 'nav-profile-avatar';
                    img.src = avatarUrl.trim();
                    img.style.cssText = 'width: 20px; height: 20px; border-radius: 50%; object-fit: cover; border: 1.5px solid #10b981; margin-right: 4px; vertical-align: middle; display: inline-block;';
                    const svg = navProf.querySelector('svg');
                    if (svg) svg.replaceWith(img);
                    else navProf.prepend(img);
                }
            } else if (existingImg) {
                existingImg.outerHTML = `<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><path d="M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2"/><circle cx="12" cy="7" r="4"/></svg>`;
            }
        }

        const initialAv = account.avatarUrl;
        if (initialAv) {
            syncNavProfileAvatar(initialAv);
        }

        if (!window._loopAvatarListenerAttached) {
            window._loopAvatarListenerAttached = true;
            window.addEventListener('loop:avatar-changed', (e) => {
                const newAv = e.detail && e.detail.avatarUrl;
                syncNavProfileAvatar(newAv);
                const drImg = document.querySelector('.mobile-user-card img, #drawerUserCard img');
                if (drImg && newAv) drImg.src = newAv;
                else if (typeof window.renderDrawerUserInfo === 'function') {
                    try { window.renderDrawerUserInfo(); } catch (err) {}
                }
                const bProf = document.getElementById('bnavProfile') || document.querySelector('#mobileBottomBar a[href*="profile"], #mobileBottomAppBar a[href*="profile"]');
                if (bProf) {
                    const existingImgs = bProf.querySelectorAll('img');
                    if (newAv) {
                        if (existingImgs.length > 0) {
                            existingImgs[0].src = newAv;
                            existingImgs[0].className = 'bottom-nav-avatar';
                            for (let i = 1; i < existingImgs.length; i++) existingImgs[i].remove();
                            const svg = bProf.querySelector('svg');
                            if (svg) svg.remove();
                        } else {
                            const svg = bProf.querySelector('svg');
                            const img = document.createElement('img');
                            img.className = 'bottom-nav-avatar';
                            img.style.cssText = 'width: 22px; height: 22px; border-radius: 50%; object-fit: cover; border: 1.5px solid #10b981; margin-bottom: 2px; display: block;';
                            img.src = newAv;
                            img.alt = 'Avatar';
                            if (svg) svg.replaceWith(img);
                            else bProf.prepend(img);
                        }
                    } else {
                        existingImgs.forEach(img => img.remove());
                        if (!bProf.querySelector('svg')) {
                            const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
                            svg.setAttribute('viewBox', '0 0 24 24');
                            svg.setAttribute('fill', 'none');
                            svg.setAttribute('stroke', 'currentColor');
                            svg.setAttribute('stroke-width', '2.2');
                            svg.innerHTML = '<path d="M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2"/><circle cx="12" cy="7" r="4"/>';
                            bProf.prepend(svg);
                        }
                    }
                }
            });
        }

        setupMobileFilters();
    }

    let lastDrawerToggleTimestamp = 0;

    function toggleMobileDrawer(e) {
        if (e) {
            if (e.preventDefault) e.preventDefault();
            if (e.stopPropagation) e.stopPropagation();
        }
        const now = Date.now();
        if (now - lastDrawerToggleTimestamp < 260) {
            return;
        }
        lastDrawerToggleTimestamp = now;

        let drawer = document.getElementById('mobileNavDrawer');
        let overlay = document.getElementById('mobileNavOverlay') || document.getElementById('mobileDrawerBackdrop');
        if (!drawer) {
            initResponsiveNav();
            drawer = document.getElementById('mobileNavDrawer');
            overlay = document.getElementById('mobileNavOverlay') || document.getElementById('mobileDrawerBackdrop');
        }
        if (!drawer) return;

        const isOpen = drawer.classList.contains('active');
        if (isOpen) {
            closeMobileDrawer();
        } else {
            openMobileDrawer();
        }
    }

    function openMobileDrawer() {
        let drawer = document.getElementById('mobileNavDrawer');
        let overlay = document.getElementById('mobileNavOverlay') || document.getElementById('mobileDrawerBackdrop');
        if (!drawer) {
            initResponsiveNav();
            drawer = document.getElementById('mobileNavDrawer');
            overlay = document.getElementById('mobileNavOverlay') || document.getElementById('mobileDrawerBackdrop');
        }
        if (!drawer) return;

        updateDrawerActiveState(drawer);
        if (typeof window.renderDrawerUserInfo === 'function') {
            try { window.renderDrawerUserInfo(); } catch(err) {}
        }

        drawer.classList.add('active');
        if (overlay) overlay.classList.add('active');
        document.body.style.overflow = 'hidden';
    }

    function closeMobileDrawer(e) {
        if (e && e.stopPropagation) e.stopPropagation();
        const drawer = document.getElementById('mobileNavDrawer');
        const overlay = document.getElementById('mobileNavOverlay') || document.getElementById('mobileDrawerBackdrop');
        if (drawer) drawer.classList.remove('active');
        if (overlay) overlay.classList.remove('active');
        document.body.style.overflow = '';
    }

    // Expose drawer controls globally
    window.toggleMobileDrawer = toggleMobileDrawer;
    window.openMobileDrawer = openMobileDrawer;
    window.closeMobileDrawer = closeMobileDrawer;
    window.toggleMobileNavDrawer = toggleMobileDrawer;
    window.closeMobileNavDrawer = closeMobileDrawer;

    // Document-level event delegation for all drawer triggers across all pages
    if (!window._loopNavDelegationAttached) {
        window._loopNavDelegationAttached = true;
        const handleDrawerAction = function(e) {
            const toggleBtn = e.target.closest('#mobileMenuBtn, .mobile-menu-btn, .btn-mobile-menu-toggle');
            if (toggleBtn) {
                toggleMobileDrawer(e);
                return;
            }

            const closeBtn = e.target.closest('.mobile-drawer-close, .btn-drawer-close, #mobileDrawerCloseBtn');
            if (closeBtn) {
                closeMobileDrawer(e);
                return;
            }

            const backdrop = e.target.closest('#mobileNavOverlay, #mobileDrawerBackdrop, .mobile-nav-overlay, .mobile-drawer-backdrop');
            if (backdrop) {
                closeMobileDrawer(e);
                return;
            }

            const drawerLink = e.target.closest('#mobileNavDrawer a, .mobile-nav-drawer a');
            if (drawerLink) {
                closeMobileDrawer(e);
            }
        };

        document.addEventListener('click', handleDrawerAction);
        document.addEventListener('touchend', function(e) {
            const toggleBtn = e.target.closest('#mobileMenuBtn, .mobile-menu-btn, .btn-mobile-menu-toggle');
            if (toggleBtn) {
                toggleMobileDrawer(e);
            }
        }, { passive: false });
    }

    function setupMobileFilters() {
        const sidebar = document.querySelector('.sidebar');
        const catalogContainer = document.querySelector('.catalog-container') || document.querySelector('.listings-wrapper') || document.querySelector('.main-layout');

        if (!sidebar || !catalogContainer) return;
        if (document.getElementById('mobileFilterTriggerBar') || document.getElementById('mobileActionBar')) return;

        const filterBar = document.createElement('div');
        filterBar.id = 'mobileFilterTriggerBar';
        filterBar.className = 'mobile-filter-bar';
        filterBar.innerHTML = `
            <button type="button" class="btn-filter-trigger" id="btnToggleMobileFilters">
                <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><line x1="4" x2="20" y1="21" y2="21"/><line x1="4" x2="20" y1="14" y2="14"/><line x1="4" x2="20" y1="7" y2="7"/><circle cx="14" cy="21" r="2"/><circle cx="8" cy="14" r="2"/><circle cx="16" cy="7" r="2"/></svg>
                <span>Фільтри та сортування</span>
            </button>
        `;

        // Insert before catalog listings / main content
        const firstChild = catalogContainer.querySelector('.catalog-header') || catalogContainer.querySelector('.listings-grid') || catalogContainer;
        firstChild.parentNode.insertBefore(filterBar, firstChild);

        document.getElementById('btnToggleMobileFilters')?.addEventListener('click', function () {
            const isVisible = sidebar.classList.contains('mobile-visible');
            if (isVisible) {
                sidebar.classList.remove('mobile-visible');
                this.classList.remove('active');
            } else {
                sidebar.classList.add('mobile-visible');
                this.classList.add('active');
                sidebar.scrollIntoView({ behavior: 'smooth', block: 'start' });
            }
        });
    }

    
    // ==========================================
    // 👑 SUBSCRIPTION HEADER LOGO BADGES (PRO & VIP)
    // ==========================================
    function injectSubscriptionBadgeStyles() {
        if (document.getElementById('loopSubBadgeStyles')) return;
        const style = document.createElement('style');
        style.id = 'loopSubBadgeStyles';
        style.textContent = `
            .loop-logo-sub-badge {
                display: inline-flex;
                align-items: center;
                gap: 4px;
                padding: 2px 7px;
                border-radius: 9999px;
                font-size: 0.68rem;
                font-weight: 900;
                letter-spacing: 0.6px;
                text-transform: uppercase;
                vertical-align: middle;
                margin-left: 7px;
                line-height: 1.2;
                box-shadow: 0 2px 8px rgba(0,0,0,0.18);
                transition: transform 0.2s cubic-bezier(0.16, 1, 0.3, 1), box-shadow 0.2s ease;
                cursor: pointer;
                text-decoration: none !important;
                user-select: none;
                flex-shrink: 0;
            }
            .loop-logo-sub-badge:hover {
                transform: translateY(-1px) scale(1.05);
            }
            .loop-logo-sub-badge.pro {
                background: linear-gradient(135deg, rgba(245, 158, 11, 0.22) 0%, rgba(217, 119, 6, 0.35) 100%);
                border: 1.5px solid rgba(245, 158, 11, 0.75);
                color: #fbbf24;
                box-shadow: 0 0 10px rgba(245, 158, 11, 0.25);
            }
            .loop-logo-sub-badge.vip {
                background: linear-gradient(135deg, rgba(168, 85, 247, 0.22) 0%, rgba(139, 92, 246, 0.38) 100%);
                border: 1.5px solid rgba(168, 85, 247, 0.75);
                color: #e9d5ff;
                box-shadow: 0 0 12px rgba(168, 85, 247, 0.3);
            }
        `;
        document.head.appendChild(style);
    }

    function renderSubscriptionLogoBadges(plan) {
        injectSubscriptionBadgeStyles();
        const isPrem = localStorage.getItem('loopIsPremium') === 'true' || Boolean(plan);
        if (!isPrem) {
            document.querySelectorAll('.loop-logo-sub-badge').forEach(el => el.remove());
            return;
        }

        const currentPlan = (plan || localStorage.getItem('loopPremiumPlan') || 'pro').toLowerCase();
        const isVip = currentPlan.includes('vip') || currentPlan.includes('brand');
        const badgeType = isVip ? 'vip' : 'pro';
        const badgeText = isVip ? 'VIP' : 'PRO';
        const badgeTitle = isVip ? 'Ваш статус: VIP Партнер (натисніть для перегляду підписки)' : 'Ваш статус: LoopMarket PRO (натисніть для перегляду підписки)';
        const svgIcon = isVip
            ? `<svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.3" stroke-linecap="round" stroke-linejoin="round"><path d="M11.562 3.266a.5.5 0 0 1 .876 0L15.39 8.87a1 1 0 0 0 1.516.294L21.183 5.5a.5.5 0 0 1 .798.519l-2.834 10.246a1 1 0 0 1-.956.734H5.81a1 1 0 0 1-.957-.734L2.02 6.02a.5.5 0 0 1 .798-.519l4.276 3.664a1 1 0 0 0 1.516-.294z"/><path d="M5 21h14"/></svg>`
            : `<svg width="11" height="11" viewBox="0 0 24 24" fill="currentColor" stroke="currentColor" stroke-width="1.5"><polygon points="12 2 15.09 8.26 22 9.27 17 14.14 18.18 21.02 12 17.77 5.82 21.02 7 14.14 2 9.27 8.91 8.26 12 2"/></svg>`;

        const targets = document.querySelectorAll('.logo, .brand-logo, a.logo, .drawer-header .logo');
        targets.forEach(logo => {
            let badge = logo.querySelector('.loop-logo-sub-badge');
            if (!badge) {
                badge = document.createElement('span');
                badge.className = `loop-logo-sub-badge ${badgeType}`;
                badge.title = badgeTitle;
                badge.innerHTML = `${svgIcon}<span>${badgeText}</span>`;
                badge.addEventListener('click', (e) => {
                    e.stopPropagation();
                    e.preventDefault();
                    window.location.href = '/profile.html#subscription';
                });
                logo.appendChild(badge);
            } else {
                badge.className = `loop-logo-sub-badge ${badgeType}`;
                badge.title = badgeTitle;
                badge.innerHTML = `${svgIcon}<span>${badgeText}</span>`;
            }
        });
    }

    async function syncSubscriptionLogoBadges() {
        if (localStorage.getItem('loopIsPremium') === 'true') {
            renderSubscriptionLogoBadges(localStorage.getItem('loopPremiumPlan'));
        }

        const token = localStorage.getItem('loopToken') || localStorage.getItem('token');
        if (!token) {
            document.querySelectorAll('.loop-logo-sub-badge').forEach(el => el.remove());
            return;
        }

        const lastCheck = sessionStorage.getItem('loop_last_sub_check');
        const now = Date.now();
        if (lastCheck && (now - parseInt(lastCheck, 10)) < 120000) {
            return;
        }
        sessionStorage.setItem('loop_last_sub_check', now.toString());

        try {
            const res = await fetch('/api/users/me', {
                headers: { 'Authorization': `Bearer ${token}` }
            });
            if (res.ok) {
                const data = await res.json();
                if (data && data.isPremium) {
                    localStorage.setItem('loopIsPremium', 'true');
                    localStorage.setItem('loopPremiumPlan', data.premiumPlan || '');
                    renderSubscriptionLogoBadges(data.premiumPlan);
                } else {
                    localStorage.removeItem('loopIsPremium');
                    localStorage.removeItem('loopPremiumPlan');
                    document.querySelectorAll('.loop-logo-sub-badge').forEach(el => el.remove());
                }
            }
        } catch (e) {}
    }

    window.renderSubscriptionLogoBadges = renderSubscriptionLogoBadges;
    window.syncSubscriptionLogoBadges = syncSubscriptionLogoBadges;

    // ==========================================
    // 📢 OLX-STYLE SKYSCRAPER & CATALOG AD BANNER
    // ==========================================
    function injectSkyscraperStyles() {
        if (document.getElementById('loopSkyscraperStyles')) return;
        const style = document.createElement('style');
        style.id = 'loopSkyscraperStyles';
        style.textContent = `
            .loop-olx-skyscraper {
                position: fixed;
                top: var(--loop-ad-top, 80px);
                bottom: 14px;
                width: var(--loop-ad-width, 220px);
                height: auto;
                max-height: calc(100vh - var(--loop-ad-top, 80px) - 14px);
                z-index: 990;
                background: var(--surface, #1e293b);
                border: 1.5px solid var(--border-color, #334155);
                border-radius: 16px;
                box-shadow: 0 12px 28px rgba(0, 0, 0, 0.22);
                overflow: hidden;
                transition: transform 0.25s ease, opacity 0.25s ease, top 0.15s ease;
                animation: loopSkyscraperSlide 0.35s ease;
                display: flex;
                flex-direction: column;
            }
            @keyframes loopSkyscraperSlide {
                from { opacity: 0; transform: translateY(14px); }
                to { opacity: 1; transform: translateY(0); }
            }
            .loop-olx-skyscraper.pos-right {
                right: var(--loop-ad-edge, 14px);
            }
            .loop-olx-skyscraper.pos-left {
                left: var(--loop-ad-edge, 14px);
            }
            .loop-olx-skyscraper.closing {
                opacity: 0;
                transform: scale(0.94);
            }
            .skyscraper-inner {
                height: 100%;
                display: flex;
                flex-direction: column;
                padding: 12px;
                gap: 10px;
                box-sizing: border-box;
            }
            .skyscraper-top-bar {
                display: flex;
                align-items: center;
                justify-content: space-between;
                padding-bottom: 6px;
                border-bottom: 1px solid var(--border-color, rgba(255,255,255,0.08));
                flex-shrink: 0;
            }
            .skyscraper-ad-tag {
                font-size: 0.68rem;
                font-weight: 800;
                text-transform: uppercase;
                color: var(--text-muted, #94a3b8);
                display: inline-flex;
                align-items: center;
                gap: 5px;
            }
            .skyscraper-ad-tag .ad-badge {
                background: rgba(16, 185, 129, 0.15);
                color: #10b981;
                padding: 1px 5px;
                border-radius: 4px;
                font-size: 0.6rem;
            }
            .skyscraper-close-btn {
                background: none;
                border: none;
                color: var(--text-muted, #94a3b8);
                font-size: 1.2rem;
                line-height: 1;
                cursor: pointer;
                padding: 2px 6px;
                border-radius: 6px;
                transition: all 0.15s;
            }
            .skyscraper-close-btn:hover {
                color: #ef4444;
                background: rgba(239, 68, 68, 0.12);
            }
            .skyscraper-body {
                flex: 1 1 auto;
                min-height: 0;
                display: flex;
                flex-direction: column;
                gap: 10px;
                overflow: hidden;
            }
            .skyscraper-media {
                flex: 1 1 auto;
                min-height: 200px;
                width: 100%;
                border-radius: 12px;
                overflow: hidden;
                background: linear-gradient(180deg, rgba(16, 185, 129, 0.06) 0%, #020617 50%, rgba(37, 99, 235, 0.06) 100%);
                border: 1px solid var(--border-color, #334155);
                display: flex;
                align-items: center;
                justify-content: center;
            }
            .skyscraper-media img {
                width: 100%;
                height: 100%;
                object-fit: contain;
                display: block;
            }
            .skyscraper-brand-box {
                flex: 1 1 auto;
                min-height: 170px;
                background: linear-gradient(135deg, rgba(16, 185, 129, 0.12) 0%, rgba(37, 99, 235, 0.12) 100%);
                border: 1px dashed rgba(16, 185, 129, 0.35);
                border-radius: 12px;
                padding: 18px 10px;
                text-align: center;
                display: flex;
                flex-direction: column;
                align-items: center;
                justify-content: center;
            }
            .skyscraper-brand-logo {
                width: 48px;
                height: 48px;
                margin: 0 auto 8px;
                background: linear-gradient(135deg, #10b981 0%, #2563eb 100%);
                border-radius: 12px;
                color: white;
                font-weight: 900;
                font-size: 1.4rem;
                display: flex;
                align-items: center;
                justify-content: center;
                box-shadow: 0 4px 12px rgba(16, 185, 129, 0.35);
            }
            .skyscraper-title {
                font-size: 0.92rem;
                font-weight: 800;
                color: var(--text-main, #f8fafc);
                line-height: 1.3;
                overflow-wrap: anywhere;
                flex-shrink: 0;
            }
            .skyscraper-desc {
                font-size: 0.78rem;
                color: var(--text-muted, #94a3b8);
                line-height: 1.4;
                overflow: hidden;
                display: -webkit-box;
                -webkit-line-clamp: 5;
                -webkit-box-orient: vertical;
                overflow-wrap: anywhere;
                flex-shrink: 0;
            }
            .skyscraper-footer {
                flex-shrink: 0;
                margin-top: auto;
            }
            .skyscraper-action-btn {
                display: flex;
                align-items: center;
                justify-content: center;
                gap: 6px;
                width: 100%;
                padding: 10px 12px;
                background: linear-gradient(135deg, #10b981 0%, #059669 100%);
                color: white !important;
                text-decoration: none;
                font-weight: 800;
                font-size: 0.8rem;
                line-height: 1.25;
                text-align: center;
                border-radius: 10px;
                box-shadow: 0 4px 12px rgba(16, 185, 129, 0.3);
                transition: transform 0.2s, box-shadow 0.2s;
            }
            .skyscraper-action-btn:hover {
                transform: translateY(-1px);
                box-shadow: 0 6px 16px rgba(16, 185, 129, 0.45);
            }
            @media (max-width: 1199px) {
                .loop-olx-skyscraper {
                    display: none !important;
                }
            }
        `;
        document.head.appendChild(style);
    }

    function buildSkyscraperRail(item, side, dismissedKey) {
        const adWrap = document.createElement('aside');
        adWrap.id = side === 'left' ? 'loopOlxSkyscraperAdLeft' : 'loopOlxSkyscraperAdRight';
        adWrap.className = 'loop-olx-skyscraper ' + (side === 'left' ? 'pos-left' : 'pos-right');

        const title = escapeNavHtml(item.title || 'Підвищуйте продажі з PRO & VIP!');
        const desc = escapeNavHtml(item.message || 'Отримуйте в 5 разів більше переглядів та пріоритет у пошуку каталогу.');
        let rawActionUrl = item.actionUrl || '/profile.html#subscription';
        if (rawActionUrl === '/profile.html' || rawActionUrl.includes('tab=settings')) {
            rawActionUrl = '/profile.html#subscription';
        }
        const safeActionUrl = window.loopSafeUrl(rawActionUrl, '/profile.html#subscription');
        const actionUrl = escapeNavHtml(safeActionUrl);
        const isExternal = safeActionUrl.startsWith('http://') || safeActionUrl.startsWith('https://');
        const targetAttr = isExternal ? 'target="_blank" rel="noopener noreferrer"' : '';
        const actionText = escapeNavHtml(item.actionText || 'Дізнатися про PRO & VIP');
        const safeImg = window.loopSafeImageUrl((item.imageUrl && item.imageUrl.trim()) ? item.imageUrl.trim() : '/images/loop-ad-banner.svg', '/images/loop-ad-banner.svg');
        const imgUrl = escapeNavHtml(safeImg);

        adWrap.innerHTML = `
            <div class="skyscraper-inner">
                <div class="skyscraper-top-bar">
                    <span class="skyscraper-ad-tag">Реклама <span class="ad-badge">PRO</span></span>
                    <button type="button" class="skyscraper-close-btn" title="Закрити рекламу" aria-label="Закрити рекламу">&times;</button>
                </div>
                <div class="skyscraper-body">
                    ${imgUrl ? `
                        <div class="skyscraper-media">
                            <img src="${imgUrl}" alt="Рекламний банер" onerror="this.onerror=null; this.parentElement.style.display='none';">
                        </div>
                    ` : `
                        <div class="skyscraper-brand-box">
                            <div class="skyscraper-brand-logo">L</div>
                            <div style="font-size: 0.65rem; font-weight: 800; letter-spacing: 0.8px; color: #10b981;">LOOP ADS</div>
                        </div>
                    `}
                    <div class="skyscraper-title">${title}</div>
                    <div class="skyscraper-desc">${desc}</div>
                </div>
                <div class="skyscraper-footer" style="display: flex; flex-direction: column; gap: 8px;">
                    <a href="${actionUrl}" ${targetAttr} class="skyscraper-action-btn">
                        <span>${actionText}</span>
                    </a>
                    <div style="display: flex; gap: 6px; width: 100%;">
                        <a href="/messages.html?partnerId=1&topic=pro" style="flex: 1; text-align: center; padding: 6px 4px; font-size: 0.76rem; font-weight: 700; border-radius: 8px; background: rgba(37, 99, 235, 0.15); border: 1px solid rgba(37, 99, 235, 0.35); color: #3b82f6; text-decoration: none;" title="Написати у внутрішній чат підтримки">Чат</a>
                        <a href="https://t.me/LoopMarketSupport" target="_blank" rel="noopener noreferrer" style="flex: 1; text-align: center; padding: 6px 4px; font-size: 0.76rem; font-weight: 700; border-radius: 8px; background: rgba(56, 189, 248, 0.15); border: 1px solid rgba(56, 189, 248, 0.35); color: #0284c7; text-decoration: none;" title="Написати в Telegram">Telegram</a>
                    </div>
                </div>
            </div>
        `;

        const closeBtn = adWrap.querySelector('.skyscraper-close-btn');
        if (closeBtn) {
            closeBtn.onclick = function() {
                sessionStorage.setItem(dismissedKey, 'true');
                localStorage.setItem(dismissedKey, 'true');
                document.querySelectorAll('.loop-olx-skyscraper').forEach(el => {
                    el.classList.add('closing');
                    setTimeout(() => el.remove(), 250);
                });
            };
        }

        return adWrap;
    }

    function renderOlxSkyscraperAd(item) {
        if (!item || item.placement === 'hidden') return;
        const dismissedKey = 'loop_ad_skyscraper_dismissed_' + (item.id || 'curr');
        if (sessionStorage.getItem(dismissedKey) === 'true' || localStorage.getItem(dismissedKey) === 'true') {
            return;
        }

        // Show side skyscraper banners on all storefront pages (including index.html), skip admin/auth utility pages
        if (isNonStorefrontRoute()) {
            return;
        }

        if (window.innerWidth < 1200) {
            renderCatalogPromoBanner(item);
        }

        injectSkyscraperStyles();
        document.querySelectorAll('.loop-olx-skyscraper').forEach(el => el.remove());

        const placement = (item.placement || 'sidebar_both').toLowerCase();
        const sides = (placement === 'sidebar_left')
            ? ['left']
            : (placement === 'sidebar_right')
                ? ['right']
                : ['left', 'right'];

        sides.forEach(side => {
            document.body.appendChild(buildSkyscraperRail(item, side, dismissedKey));
        });
        bindSkyscraperTopSync();
    }
    window.renderOlxSkyscraperAd = renderOlxSkyscraperAd;

    function renderCatalogPromoBanner(item) {
        const slot = document.getElementById('catalogPromoSlot');
        if (!slot) return;
        const dismissedKey = 'loop_catalog_promo_dismissed_' + (item.id || 'curr');
        if (localStorage.getItem(dismissedKey) === 'true') {
            slot.style.display = 'none';
            return;
        }

        slot.style.display = 'block';
        const title = escapeNavHtml(item.title || 'Підвищуйте продажі з PRO & VIP!');
        const desc = escapeNavHtml(item.message || 'Отримуйте в 5 разів більше переглядів, пріоритет у каталозі та бейдж перевіреного продавця.');
        let rawActionUrl = item.actionUrl || '/profile.html#subscription';
        if (rawActionUrl === '/profile.html' || rawActionUrl.includes('tab=settings')) {
            rawActionUrl = '/profile.html#subscription';
        }
        const safeActionUrl = window.loopSafeUrl(rawActionUrl, '/profile.html#subscription');
        const actionUrl = escapeNavHtml(safeActionUrl);
        const actionText = escapeNavHtml(item.actionText || 'Дізнатися про PRO & VIP');
        const safeImg = item.imageUrl ? window.loopSafeImageUrl(item.imageUrl.trim(), '') : '';
        const imgUrl = escapeNavHtml(safeImg);
        const isExternal = safeActionUrl.startsWith('http://') || safeActionUrl.startsWith('https://');
        const targetAttr = isExternal ? 'target="_blank" rel="noopener noreferrer"' : '';
        const promoNumericId = Number.isFinite(Number(item.id)) ? Number(item.id) : 'curr';

        slot.innerHTML = `
            <div class="olx-promo-banner" id="olxPromoBanner" style="position: relative;">
                <div class="olx-promo-left" style="display: flex; align-items: center; gap: 14px;">
                    ${imgUrl ? `
                        <img src="${imgUrl}" style="width: 56px; height: 56px; border-radius: 12px; object-fit: cover; border: 1px solid var(--border-color);" alt="Promo">
                    ` : `
                        <div class="olx-promo-logo-box">
                            <span class="olx-promo-logo">PRO</span>
                            <span class="olx-promo-badge">VIP</span>
                        </div>
                    `}
                    <div class="olx-promo-text">
                        <div class="olx-promo-title" style="display: flex; align-items: center; gap: 8px;">
                            <svg class="loop-svg-icon" width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="#f59e0b" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M11.562 3.266a.5.5 0 0 1 .876 0L15.39 8.87a1 1 0 0 0 1.516.294L21.183 5.5a.5.5 0 0 1 .798.519l-2.834 10.246a1 1 0 0 1-.956.734H5.81a1 1 0 0 1-.957-.734L2.02 6.02a.5.5 0 0 1 .798-.519l4.276 3.664a1 1 0 0 0 1.516-.294z"/><path d="M5 21h14"/></svg>
                            <span>${title}</span>
                        </div>
                        <div class="olx-promo-sub">${desc}</div>
                    </div>
                </div>
                <div class="olx-promo-actions" style="display: flex; align-items: center; gap: 8px; flex-wrap: wrap;">
                    <a href="${actionUrl}" ${targetAttr} class="olx-promo-btn" style="background: linear-gradient(135deg, #f59e0b, #d97706); color: #fff;">
                        <span>${actionText}</span>
                    </a>
                    <a href="/messages.html?partnerId=1&topic=pro" class="olx-promo-btn" style="background: rgba(37, 99, 235, 0.15); border: 1.5px solid rgba(37, 99, 235, 0.4); color: #3b82f6;">
                        <span>Чат</span>
                    </a>
                    <a href="https://t.me/LoopMarketSupport" target="_blank" rel="noopener noreferrer" class="olx-promo-btn" style="background: rgba(56, 189, 248, 0.15); border: 1.5px solid rgba(56, 189, 248, 0.4); color: #0284c7;">
                        <span>Telegram</span>
                    </a>
                    <button type="button" class="olx-promo-close" title="Закрити рекламу">&times;</button>
                </div>
            </div>
        `;
        const closePromoBtn = slot.querySelector('.olx-promo-close');
        if (closePromoBtn) {
            closePromoBtn.addEventListener('click', () => window.dismissCustomCatalogPromo(promoNumericId));
        }
    }
    window.renderCatalogPromoBanner = renderCatalogPromoBanner;

    window.dismissCustomCatalogPromo = function(id) {
        const slot = document.getElementById('catalogPromoSlot');
        if (slot) {
            slot.style.transition = 'opacity 0.25s, transform 0.25s';
            slot.style.opacity = '0';
            slot.style.transform = 'translateY(-10px)';
            setTimeout(() => { slot.style.display = 'none'; }, 250);
        }
        localStorage.setItem('loop_catalog_promo_dismissed_' + (id || 'curr'), 'true');
        localStorage.setItem('loop_catalog_promo_dismissed', 'true');
    };
    window.dismissCatalogPromo = function(id) {
        window.dismissCustomCatalogPromo(id || 'default');
    };

    async function checkSiteAnnouncement() {
        try {
            const path = window.location.pathname.toLowerCase();
            let pageKey = 'all';
            if (path.includes('details') || path.includes('product')) pageKey = 'details';
            else if (path.includes('services')) pageKey = 'services';
            else if (path === '/' || path.includes('index')) pageKey = 'home';
            else if (path.includes('create')) pageKey = 'create';

            const res = await fetch('/api/admin/announcement/active?page=' + pageKey);
            if (!res.ok) return;
            const data = await res.json();
            if (!data || !data.hasActive) return;

            // Explicit handling for Ad Banner (Skyscraper or Catalog)
            if (data.adBanner) {
                if (data.adBanner.placement === 'catalog') {
                    renderCatalogPromoBanner(data.adBanner);
                } else if (data.adBanner.placement && data.adBanner.placement.startsWith('sidebar')) {
                    renderOlxSkyscraperAd(data.adBanner);
                }
            }

            // Explicit handling for Info Banner (Header or Modal)
            if (data.infoBanner) {
                const info = data.infoBanner;
                const dismissedKey = 'loop_dismissed_announcement_' + info.id;
                if (localStorage.getItem(dismissedKey) !== 'true') {
                    if (info.placement === 'top' || info.placement === 'header' || !info.placement) {
                        const bannerId = 'siteAnnouncementBanner_' + info.id;
                        if (!document.getElementById(bannerId)) {
                            const banner = document.createElement('div');
                            banner.id = bannerId;
                            let bg = 'linear-gradient(90deg, #d97706 0%, #f59e0b 100%)';
                            let icon = '<svg class="loop-svg-icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3Z"/><path d="M12 9v4M12 17h.01"/></svg>';
                            if (info.type === 'danger') { bg = 'linear-gradient(90deg, #dc2626 0%, #ef4444 100%)'; icon = '<svg class="loop-svg-icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="10"/><path d="m4.9 4.9 14.2 14.2"/></svg>'; }
                            else if (info.type === 'promo' || info.type === 'success') { bg = 'linear-gradient(90deg, #059669 0%, #10b981 100%)'; icon = '<svg class="loop-svg-icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M12.586 2.586A2 2 0 0 0 11.172 2H4a2 2 0 0 0-2 2v7.172a2 2 0 0 0 .586 1.414l8.704 8.704a2.426 2.426 0 0 0 3.42 0l6.58-6.58a2.426 2.426 0 0 0 0-3.42z"/><circle cx="7.5" cy="7.5" r=".5" fill="currentColor"/></svg>'; }
                            else if (info.type === 'info') { bg = 'linear-gradient(90deg, #1d4ed8 0%, #2563eb 100%)'; icon = '<svg class="loop-svg-icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="10"/><path d="M12 16v-4M12 8h.01"/></svg>'; }

                            banner.style.cssText = 'background: ' + bg + '; color: #ffffff; padding: 11px 18px; font-size: 0.88rem; font-weight: 600; text-align: center; display: flex; align-items: center; justify-content: center; gap: 10px; z-index: 1000; position: relative; box-shadow: 0 3px 12px rgba(0,0,0,0.18); flex-wrap: wrap;';
                            let rawInfoUrl = (info.actionUrl || '').trim();
                            if (rawInfoUrl === '/profile.html' || rawInfoUrl.includes('tab=settings')) {
                                rawInfoUrl = '/profile.html#subscription';
                            }
                            const safeInfoUrl = rawInfoUrl ? window.loopSafeUrl(rawInfoUrl, '') : '';
                            const isInfoExternal = safeInfoUrl.startsWith('http://') || safeInfoUrl.startsWith('https://');
                            const targetInfoAttr = isInfoExternal ? 'target="_blank" rel="noopener noreferrer"' : '';
                            const actionBtn = (safeInfoUrl && info.actionText)
                                ? `<a href="${escapeNavHtml(safeInfoUrl)}" ${targetInfoAttr} style="margin-left: 8px; background: rgba(255,255,255,0.22); color: white; padding: 3px 12px; border-radius: 8px; text-decoration: none; font-weight: 800; font-size: 0.82rem; border: 1px solid rgba(255,255,255,0.4); display: inline-flex; align-items: center; gap: 4px;">${escapeNavHtml(info.actionText)} &rarr;</a>`
                                : '';
                            const titleHtml = info.title ? `<strong style="font-weight: 800; letter-spacing: 0.3px;">${escapeNavHtml(info.title)}:</strong> ` : '';
                            banner.innerHTML = `<span>${icon} ${titleHtml}${escapeNavHtml(info.message)}</span>${actionBtn}<button class="close-ann-btn" title="Закрити оголошення" style="background: none; border: none; color: white; cursor: pointer; font-size: 1.35rem; line-height: 1; margin-left: 12px; opacity: 0.9; padding: 2px 6px; border-radius: 4px;">&times;</button>`;
                            const cBtn = banner.querySelector('.close-ann-btn');
                            if (cBtn) {
                                cBtn.onclick = function() {
                                    localStorage.setItem(dismissedKey, 'true');
                                    banner.remove();
                                    syncSkyscraperTopOffset();
                                };
                            }
                            document.body.prepend(banner);
                            syncSkyscraperTopOffset();
                        }
                    }
                }
            }

            const items = data.announcements || (data.message ? [data] : []);

            for (const item of items) {
                if (!item || !item.message) continue;
                const dismissedKey = 'loop_dismissed_announcement_' + item.id;
                if (localStorage.getItem(dismissedKey) === 'true') {
                    continue; // Закрито цим користувачем - більше не показувати
                }

                // 1. TOP HEADER BANNER
                if (!item.placement || item.placement === 'top' || item.placement === 'header') {
                    const bannerId = 'siteAnnouncementBanner_' + item.id;
                    if (document.getElementById(bannerId)) continue;

                    const banner = document.createElement('div');
                    banner.id = bannerId;
                    
                    let bg = 'linear-gradient(90deg, #d97706 0%, #f59e0b 100%)';
                    let icon = '<svg class="loop-svg-icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3Z"/><path d="M12 9v4M12 17h.01"/></svg>';
                    if (item.type === 'danger') {
                        bg = 'linear-gradient(90deg, #dc2626 0%, #ef4444 100%)';
                        icon = '<svg class="loop-svg-icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="10"/><path d="m4.9 4.9 14.2 14.2"/></svg>';
                    } else if (item.type === 'promo') {
                        bg = 'linear-gradient(90deg, #059669 0%, #10b981 100%)';
                        icon = '<svg class="loop-svg-icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M12.586 2.586A2 2 0 0 0 11.172 2H4a2 2 0 0 0-2 2v7.172a2 2 0 0 0 .586 1.414l8.704 8.704a2.426 2.426 0 0 0 3.42 0l6.58-6.58a2.426 2.426 0 0 0 0-3.42z"/><circle cx="7.5" cy="7.5" r=".5" fill="currentColor"/></svg>';
                    } else if (item.type === 'info') {
                        bg = 'linear-gradient(90deg, #1d4ed8 0%, #2563eb 100%)';
                        icon = '<svg class="loop-svg-icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="10"/><path d="M12 16v-4M12 8h.01"/></svg>';
                    }

                    banner.style.cssText = 'background: ' + bg + '; color: #ffffff; padding: 11px 18px; font-size: 0.88rem; font-weight: 600; text-align: center; display: flex; align-items: center; justify-content: center; gap: 10px; z-index: 1000; position: relative; box-shadow: 0 3px 12px rgba(0,0,0,0.18); flex-wrap: wrap;';
                    
                    let rawAnnUrl = (item.actionUrl || '').trim();
                    if (rawAnnUrl === '/profile.html' || rawAnnUrl.includes('tab=settings')) {
                        rawAnnUrl = '/profile.html#subscription';
                    }
                    const safeAnnUrl = rawAnnUrl ? window.loopSafeUrl(rawAnnUrl, '') : '';
                    const isAnnExternal = safeAnnUrl.startsWith('http://') || safeAnnUrl.startsWith('https://');
                    const targetAnnAttr = isAnnExternal ? 'target="_blank" rel="noopener noreferrer"' : '';
                    const actionBtn = (safeAnnUrl && item.actionText)
                        ? `<a href="${escapeNavHtml(safeAnnUrl)}" ${targetAnnAttr} style="margin-left: 8px; background: rgba(255,255,255,0.22); color: white; padding: 3px 12px; border-radius: 8px; text-decoration: none; font-weight: 800; font-size: 0.82rem; border: 1px solid rgba(255,255,255,0.4); display: inline-flex; align-items: center; gap: 4px;">${escapeNavHtml(item.actionText)} &rarr;</a>`
                        : '';

                    const titleHtml = item.title ? `<strong style="font-weight: 800; letter-spacing: 0.3px;">${escapeNavHtml(item.title)}:</strong> ` : '';

                    banner.innerHTML = `<span>${icon} ${titleHtml}${escapeNavHtml(item.message)}</span>${actionBtn}<button class="close-ann-btn" title="Закрити оголошення назавжди" style="background: none; border: none; color: white; cursor: pointer; font-size: 1.35rem; line-height: 1; margin-left: 12px; opacity: 0.9; padding: 2px 6px; border-radius: 4px;">&times;</button>`;

                    const closeBtn = banner.querySelector('.close-ann-btn');
                    if (closeBtn) {
                        closeBtn.onclick = function() {
                            localStorage.setItem(dismissedKey, 'true');
                            banner.remove();
                            syncSkyscraperTopOffset();
                        };
                    }
                    document.body.prepend(banner);
                    syncSkyscraperTopOffset();
                }

                // 3. OLX-STYLE SKYSCRAPER SIDEBAR BANNER (RIGHT OR LEFT)
                if (item.placement === 'sidebar_right' || item.placement === 'sidebar_left' || (item.type === 'promo' && item.placement && item.placement.startsWith('sidebar'))) {
                    renderOlxSkyscraperAd(item);
                }

                // 4. CATALOG IN-GRID PROMO BANNER
                if (item.placement === 'catalog') {
                    renderCatalogPromoBanner(item);
                }

                // 2. MODAL POPUP
                if (item.placement === 'modal') {
                    const modalId = 'siteAnnouncementModal_' + item.id;
                    if (document.getElementById(modalId)) continue;

                    const overlay = document.createElement('div');
                    overlay.id = modalId;
                    overlay.style.cssText = 'position: fixed; inset: 0; background: rgba(0,0,0,0.7); backdrop-filter: blur(6px); z-index: 999999; display: flex; align-items: center; justify-content: center; padding: 18px;';
                    
                    overlay.innerHTML = `
                        <div style="background: var(--surface, #1e293b); border: 1.5px solid var(--border-color, #334155); border-radius: 20px; max-width: 500px; width: 100%; padding: 24px; box-shadow: 0 25px 50px rgba(0,0,0,0.5); color: var(--text-main, #f8fafc); position: relative;">
                            <div style="display: flex; justify-content: space-between; align-items: flex-start; margin-bottom: 12px;">
                                <h3 style="margin: 0; font-size: 1.2rem; font-weight: 800; display: flex; align-items: center; gap: 8px;">
                                    <span style="display:inline-flex;align-items:center;color:#10b981;"><svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="m3 11 18-5v12L3 13v-2z" fill="#10b981" fill-opacity="0.16"/><path d="M11.6 16.8a3 3 0 1 1-5.8-1.6"/></svg></span>
                                    <span>${escapeNavHtml(item.title || 'Повідомлення платформи')}</span>
                                </h3>
                                <button type="button" class="close-modal-ann" style="background: none; border: none; font-size: 1.5rem; color: var(--text-muted, #94a3b8); cursor: pointer; line-height: 1;">&times;</button>
                            </div>
                            <p style="font-size: 0.92rem; color: var(--text-muted, #cbd5e1); line-height: 1.5; margin-bottom: 18px;">
                                ${escapeNavHtml(item.message)}
                            </p>
                            <div style="display: flex; justify-content: flex-end; gap: 10px; flex-wrap: wrap;">
                                ${(() => {
                                    if (!item.actionUrl) return '';
                                    let rawModalUrl = item.actionUrl.trim();
                                    if (rawModalUrl === '/profile.html' || rawModalUrl.includes('tab=settings')) {
                                        rawModalUrl = '/profile.html#subscription';
                                    }
                                    const safeModalUrl = window.loopSafeUrl(rawModalUrl, '');
                                    if (!safeModalUrl) return '';
                                    const isModalExternal = safeModalUrl.startsWith('http://') || safeModalUrl.startsWith('https://');
                                    const targetModalAttr = isModalExternal ? 'target="_blank" rel="noopener noreferrer"' : '';
                                    return `<a href="${escapeNavHtml(safeModalUrl)}" ${targetModalAttr} style="background: #2563eb; color: white; padding: 9px 18px; border-radius: 10px; font-weight: 700; text-decoration: none; font-size: 0.88rem;">${escapeNavHtml(item.actionText || 'Дізнатися більше')}</a>`;
                                })()}
                                <button type="button" class="close-modal-ann" style="background: rgba(255,255,255,0.08); border: 1px solid var(--border-color, #334155); color: var(--text-main, #fff); padding: 9px 18px; border-radius: 10px; font-weight: 700; cursor: pointer; font-size: 0.88rem;">Закрити</button>
                            </div>
                        </div>
                    `;

                    overlay.querySelectorAll('.close-modal-ann').forEach(btn => {
                        btn.onclick = function() {
                            localStorage.setItem(dismissedKey, 'true');
                            overlay.remove();
                        };
                    });
                    document.body.appendChild(overlay);
                }
            }
        } catch(e) {}
    }

    
    // ==========================================
    // 🔔 REAL-TIME NOTIFICATION CENTER SYSTEM
    // ==========================================
    let globalNotifsList = [];

    function setupNotificationCenter() {
        if (isNonStorefrontRoute()) return;
        const token = localStorage.getItem('token') || localStorage.getItem('loopToken');
        if (!token) return;

        // Clean up any duplicate notification buttons if multiple exist
        const existingBtns = Array.from(document.querySelectorAll('#notifBtn, .btn-icon[onclick*="toggleNotifications"], [onclick*="toggleGlobalNotifications"]'));
        if (existingBtns.length > 1) {
            for (let i = 0; i < existingBtns.length - 1; i++) {
                const b = existingBtns[i];
                if (b.parentElement && b.parentElement.firstElementChild === b) {
                    b.remove();
                }
            }
        }

        let notifBtn = document.getElementById('notifBtn') 
                    || document.querySelector('[onclick*="toggleNotifications"]') 
                    || document.querySelector('[onclick*="toggleGlobalNotifications"]')
                    || document.querySelector('.btn-icon[title*="повіщ"]')
                    || document.querySelector('.icon-btn[title*="повіщ"]');

        if (notifBtn) {
            notifBtn.id = 'notifBtn';
        } else {
            const container = document.querySelector('.nav-actions') || document.querySelector('.header-right') || document.getElementById('dynamicIcons');
            if (container) {
                notifBtn = document.createElement('button');
                notifBtn.id = 'notifBtn';
                notifBtn.className = 'btn-icon';
                notifBtn.title = 'Сповіщення';
                notifBtn.style.cssText = 'position: relative; background: var(--surface-hover); border: 1px solid var(--border-color); border-radius: 10px; width: 40px; height: 40px; display: inline-flex; align-items: center; justify-content: center; cursor: pointer; color: var(--text-main); transition: 0.2s;';
                notifBtn.innerHTML = `
                    <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M6 8a6 6 0 0 1 12 0c0 7 3 9 3 9H3s3-2 3-9"/><path d="M10.3 21a1.94 1.94 0 0 0 3.4 0"/></svg>
                    <span class="notif-badge" id="notifBadge" style="display: none; position: absolute; top: -4px; right: -4px; background: #ef4444; color: white; border-radius: 10px; font-size: 0.7rem; font-weight: 800; padding: 2px 6px; border: 2px solid var(--surface);"></span>
                `;
                const themeBtn = document.getElementById('themeToggleBtn') || document.getElementById('themeToggle') || container.querySelector('.btn-create-top') || container.querySelector('.btn-primary');
                if (themeBtn) {
                    container.insertBefore(notifBtn, themeBtn);
                } else {
                    container.appendChild(notifBtn);
                }
            }
        }

        let notifDropdown = document.getElementById('notifDropdown');
        if (notifBtn && !notifDropdown) {
            notifDropdown = document.createElement('div');
            notifDropdown.id = 'notifDropdown';
            notifDropdown.className = 'notif-dropdown';
            notifDropdown.style.cssText = 'display: none; position: absolute; top: 62px; right: 20px; width: 340px; max-width: calc(100vw - 30px); background: var(--surface); border: 1.5px solid var(--border-color); border-radius: 16px; box-shadow: 0 16px 40px rgba(0,0,0,0.3); z-index: 2100; overflow: hidden;';
            notifDropdown.innerHTML = `
                <div style="display: flex; justify-content: space-between; align-items: center; padding: 14px 16px; border-bottom: 1px solid var(--border-color); background: var(--bg-color);">
                    <span style="font-weight: 800; font-size: 0.95rem; color: var(--text-main); display: inline-flex; align-items: center; gap: 7px;"><svg class="loop-svg-icon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="#10b981" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M6 8a6 6 0 0 1 12 0c0 7 3 9 3 9H3s3-2 3-9" fill="#10b981" fill-opacity="0.15"/><path d="M10.3 21a1.94 1.94 0 0 0 3.4 0"/></svg> Центр сповіщень</span>
                    <button type="button" id="btnMarkAllNotifsRead" style="background: none; border: none; font-size: 0.78rem; color: #2563eb; cursor: pointer; font-weight: 700; padding: 0;">Позначити всі</button>
                </div>
                <div class="notif-body" id="notifList" style="max-height: 380px; overflow-y: auto; padding: 6px 0;">
                    <p style="padding: 20px; text-align: center; color: var(--text-muted); font-size: 0.85rem;">Завантаження сповіщень...</p>
                </div>
            `;
            document.body.appendChild(notifDropdown);
        }

        if (notifBtn) {
            notifBtn.onclick = function(e) {
                e.stopPropagation();
                toggleGlobalNotifications();
            };
        }

        window.toggleNotifications = toggleGlobalNotifications;

        const markAllBtn = document.getElementById('btnMarkAllNotifsRead');
        if (markAllBtn) {
            markAllBtn.onclick = clearGlobalNotifications;
        }

        window.addEventListener('click', function(e) {
            if (notifDropdown && notifBtn && !notifDropdown.contains(e.target) && !notifBtn.contains(e.target)) {
                notifDropdown.style.display = 'none';
                notifDropdown.classList.remove('active');
            }
        });

        loadGlobalNotifications();
        connectSignalRForNotifications(token);
    }

    function toggleGlobalNotifications() {
        const notifDropdown = document.getElementById('notifDropdown');
        if (!notifDropdown) return;

        const isVisible = notifDropdown.style.display === 'block' || notifDropdown.classList.contains('active');
        if (isVisible) {
            notifDropdown.style.display = 'none';
            notifDropdown.classList.remove('active');
        } else {
            notifDropdown.style.display = 'block';
            notifDropdown.classList.add('active');
            loadGlobalNotifications();
        }
    }

    async function loadGlobalNotifications() {
        const token = localStorage.getItem('token') || localStorage.getItem('loopToken');
        if (!token) return;

        try {
            const res = await fetch('/api/notifications?wrapped=true', {
                headers: { 'Authorization': `Bearer ${token}` }
            });
            if (res.ok) {
                const data = await res.json();
                const items = Array.isArray(data) ? data : (data.items || []);
                const unreadCount = data.unreadCount !== undefined ? data.unreadCount : items.filter(n => !n.isRead).length;
                globalNotifsList = items;
                renderGlobalNotifications(items, unreadCount);
            }
        } catch (e) {
            console.error('Помилка завантаження сповіщень:', e);
        }
    }

    function renderNotifItemHtml(n) {
        const isUnread = !n.isRead;
        const timeAgo = escapeNavHtml(formatTimeAgo(n.createdAt));
        const rawTitle = String(n.title || '');
        const safeTitle = escapeNavHtml(rawTitle);
        const safeMessage = escapeNavHtml(n.message || '');
        const safeLink = window.loopSafeUrl(n.link || '#', '#');
        const safeNotifId = Number.isFinite(Number(n.id)) ? Number(n.id) : 0;
        const icon = rawTitle.includes('замовлення') || rawTitle.includes('доставк') ? '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="#3b82f6" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M21 8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16Z"/><path d="m3.3 7 8.7 5 8.7-5"/><path d="M12 22V12"/></svg>' :
                     (rawTitle.includes('відгук') ? '<svg width="18" height="18" viewBox="0 0 24 24" fill="#f59e0b" stroke="#f59e0b" stroke-width="2" stroke-linejoin="round"><polygon points="12 2 15.09 8.26 22 9.27 17 14.14 18.18 21.02 12 17.77 5.82 21.02 7 14.14 2 9.27 8.91 8.26 12 2"/></svg>' :
                     (rawTitle.includes('повідомлення') ? '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="#10b981" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z"/></svg>' :
                     (rawTitle.includes('безпек') || rawTitle.includes('Захист') ? '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="#10b981" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/></svg>' : '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="#f59e0b" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M6 8a6 6 0 0 1 12 0c0 7 3 9 3 9H3s3-2 3-9"/><path d="M10.3 21a1.94 1.94 0 0 0 3.4 0"/></svg>')));

        return `
            <a href="${escapeNavHtml(safeLink)}" class="loop-notif-link-item" data-notif-id="${safeNotifId}" data-notif-link="${escapeNavHtml(safeLink)}" style="display: flex; align-items: flex-start; gap: 12px; padding: 12px 16px; text-decoration: none; border-bottom: 1px solid var(--border-color); background: ${isUnread ? 'rgba(16, 185, 129, 0.08)' : 'transparent'}; transition: background 0.2s;">
                <div style="width: 36px; height: 36px; border-radius: 10px; background: var(--bg-color); border: 1px solid var(--border-color); display: flex; align-items: center; justify-content: center; font-size: 1.1rem; flex-shrink: 0;">
                    ${icon}
                </div>
                <div style="flex-grow: 1; min-width: 0;">
                    <div style="display: flex; justify-content: space-between; align-items: baseline; gap: 6px;">
                        <div style="font-weight: 700; font-size: 0.88rem; color: var(--text-main); white-space: nowrap; overflow: hidden; text-overflow: ellipsis;">${safeTitle}</div>
                        <span style="font-size: 0.72rem; color: var(--text-muted); flex-shrink: 0;">${timeAgo}</span>
                    </div>
                    <div style="font-size: 0.82rem; color: var(--text-muted); margin-top: 2px; line-height: 1.35; display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden;">${safeMessage}</div>
                </div>
                ${isUnread ? '<div style="width: 8px; height: 8px; border-radius: 50%; background: #10b981; flex-shrink: 0; margin-top: 6px;"></div>' : ''}
            </a>
        `;
    }

    function renderGlobalNotifications(items, unreadCount) {
        const badges = [document.getElementById('notifBadge'), document.getElementById('globalUnreadBadge')].filter(Boolean);
        badges.forEach(badge => {
            if (unreadCount > 0) {
                badge.innerText = unreadCount > 99 ? '99+' : unreadCount;
                badge.style.setProperty('display', 'inline-flex', 'important');
            } else {
                badge.style.setProperty('display', 'none', 'important');
            }
        });

        // Update header action button if present
        const markBtns = document.querySelectorAll('#btnMarkAllNotifsRead, #notifDropdown .notif-header span[onclick*="clearNotifications"], .notif-header span[onclick*="clearNotifications"]');
        markBtns.forEach(btn => {
            if (unreadCount > 0) {
                btn.innerText = 'Позначити прочитаними';
                btn.style.color = '#2563eb';
                btn.style.cursor = 'pointer';
            } else {
                btn.innerText = 'Всі прочитано ✓';
                btn.style.color = 'var(--text-muted)';
                btn.style.cursor = 'default';
            }
        });

        const list = document.getElementById('notifList');
        if (!list) return;

        if (!items || items.length === 0) {
            list.innerHTML = `
                <div style="padding: 34px 20px; text-align: center; color: var(--text-muted); animation: fadeIn 0.25s ease;">
                    <div style="margin-bottom: 10px; color: var(--text-muted); opacity: 0.7;"><svg width="34" height="34" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M8.7 3A6 6 0 0 1 18 8a21.3 21.3 0 0 0 .6 5"/><path d="M17 17H3s3-2 3-9a4.67 4.67 0 0 1 .3-1.7"/><path d="M10.3 21a1.94 1.94 0 0 0 3.4 0"/><path d="m2 2 20 20"/></svg></div>
                    <div style="font-weight: 700; font-size: 0.9rem; color: var(--text-main);">У вас немає сповіщень</div>
                    <div style="font-size: 0.8rem; margin-top: 4px;">Тут з'являтимуться оновлення замовлень, повідомлення та відгуки</div>
                </div>
            `;
            return;
        }

        if (unreadCount === 0) {
            list.innerHTML = `
                <div class="notif-empty-state" style="padding: 34px 20px; text-align: center; animation: fadeIn 0.25s ease;">
                    <div style="width: 52px; height: 52px; margin: 0 auto 12px; border-radius: 50%; background: rgba(16, 185, 129, 0.12); border: 1.5px solid rgba(16, 185, 129, 0.25); display: flex; align-items: center; justify-content: center; color: #10b981;">
                        <svg width="26" height="26" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round">
                            <polyline points="20 6 9 17 4 12"></polyline>
                        </svg>
                    </div>
                    <div style="font-weight: 800; font-size: 0.95rem; color: var(--text-main); margin-bottom: 4px;">Всі сповіщення прочитано! 🎉</div>
                    <div style="font-size: 0.8rem; color: var(--text-muted); line-height: 1.45; max-width: 250px; margin: 0 auto 12px;">
                        У вас немає нових сповіщень. Ви в курсі всіх подій на LoopMarket.
                    </div>
                    <button type="button" class="btn-toggle-notif-history" onclick="window.toggleReadNotifsHistory()" style="background: var(--surface-hover, rgba(255,255,255,0.06)); border: 1px solid var(--border-color); color: var(--text-muted); font-size: 0.78rem; font-weight: 600; padding: 6px 14px; border-radius: 8px; cursor: pointer; transition: 0.2s;">
                        Показати історію (${items.length})
                    </button>
                    <div id="readNotifsHistoryContainer" style="display: none; margin-top: 14px; text-align: left; border-top: 1px solid var(--border-color); max-height: 280px; overflow-y: auto;">
                        ${items.map(renderNotifItemHtml).join('')}
                    </div>
                </div>
            `;
            return;
        }

        const unreadItems = items.filter(n => !n.isRead);
        const readItems = items.filter(n => n.isRead);

        let html = unreadItems.map(renderNotifItemHtml).join('');
        if (readItems.length > 0) {
            html += `
                <div style="padding: 10px 16px; background: var(--bg-color); font-size: 0.75rem; font-weight: 700; color: var(--text-muted); border-top: 1px solid var(--border-color); border-bottom: 1px solid var(--border-color); display: flex; justify-content: space-between; align-items: center;">
                    <span>Раніше прочитані (${readItems.length})</span>
                    <button type="button" onclick="window.toggleReadSection()" id="btnToggleReadSec" style="background: none; border: none; font-size: 0.75rem; color: #2563eb; cursor: pointer; font-weight: 600; padding: 0;">Показати</button>
                </div>
                <div id="readNotifsSection" style="display: none;">
                    ${readItems.map(renderNotifItemHtml).join('')}
                </div>
            `;
        }
        list.innerHTML = html;
    }

    window.toggleReadNotifsHistory = function() {
        const c = document.getElementById('readNotifsHistoryContainer');
        const btn = document.querySelector('.btn-toggle-notif-history');
        if (!c) return;
        const isHidden = c.style.display === 'none' || !c.style.display;
        if (isHidden) {
            c.style.display = 'block';
            if (btn) btn.innerText = 'Сховати історію';
        } else {
            c.style.display = 'none';
            const count = (globalNotifsList && globalNotifsList.length) || 0;
            if (btn) btn.innerText = `Показати історію (${count})`;
        }
    };

    window.toggleReadSection = function() {
        const sec = document.getElementById('readNotifsSection');
        const btn = document.getElementById('btnToggleReadSec');
        if (!sec) return;
        const isHidden = sec.style.display === 'none' || !sec.style.display;
        if (isHidden) {
            sec.style.display = 'block';
            if (btn) btn.innerText = 'Сховати';
        } else {
            sec.style.display = 'none';
            if (btn) btn.innerText = 'Показати';
        }
    };

    window.handleNotifClick = async function(event, notifId, link) {
        const token = localStorage.getItem('token') || localStorage.getItem('loopToken');
        const safeId = Number(notifId);
        if (token && Number.isFinite(safeId) && safeId > 0) {
            fetch(`/api/notifications/${safeId}/read`, {
                method: 'PUT',
                headers: { 'Authorization': `Bearer ${token}` }
            }).catch(() => {});
        }
        const safeTarget = window.loopSafeUrl(link, '');
        if (safeTarget && safeTarget !== '#') {
            event.preventDefault();
            window.location.href = safeTarget;
        }
    };

    // Делегований безпечний обробник кліків по сповіщеннях (без inline onclick)
    document.addEventListener('click', function(e) {
        const item = e.target.closest('a.loop-notif-link-item');
        if (!item) return;
        const notifId = item.getAttribute('data-notif-id');
        const link = item.getAttribute('data-notif-link') || item.getAttribute('href') || '#';
        window.handleNotifClick(e, notifId, link);
    });

    async function clearGlobalNotifications() {
        const token = localStorage.getItem('token') || localStorage.getItem('loopToken');
        const badges = [document.getElementById('notifBadge'), document.getElementById('globalUnreadBadge')].filter(Boolean);
        badges.forEach(b => b.style.setProperty('display', 'none', 'important'));

        // Optimistically update memory and re-render
        if (globalNotifsList && Array.isArray(globalNotifsList)) {
            globalNotifsList.forEach(n => n.isRead = true);
        }
        renderGlobalNotifications(globalNotifsList || [], 0);

        if (window.LoopToast && typeof window.LoopToast.success === 'function') {
            window.LoopToast.success("Всі сповіщення позначено як прочитані! 🎉");
        }

        if (token) {
            try {
                await fetch('/api/notifications/mark-read', {
                    method: 'POST',
                    headers: { 'Authorization': `Bearer ${token}` }
                });
            } catch (e) {
                console.error(e);
            }
        }
    }
    window.clearNotifications = clearGlobalNotifications;
    window.clearGlobalNotifications = clearGlobalNotifications;

    function formatTimeAgo(dateStr) {
        if (!dateStr) return '';
        const date = new Date(dateStr);
        const now = new Date();
        const diffMs = now - date;
        const diffSec = Math.floor(diffMs / 1000);
        const diffMin = Math.floor(diffSec / 60);
        const diffHours = Math.floor(diffMin / 60);
        const diffDays = Math.floor(diffHours / 24);

        if (diffSec < 45) return 'щойно';
        if (diffMin < 60) return `${diffMin} хв`;
        if (diffHours < 24) return `${diffHours} год`;
        if (diffDays === 1) return 'вчора';
        if (diffDays < 7) return `${diffDays} дн`;
        return date.toLocaleDateString('uk-UA', { day: 'numeric', month: 'short' });
    }

    function connectSignalRForNotifications(token) {
        if (!window.signalR) {
            const script = document.createElement('script');
            script.src = 'https://cdnjs.cloudflare.com/ajax/libs/microsoft-signalr/7.0.5/signalr.min.js';
            script.integrity = 'sha384-s8+CNpBuEeVEfTVqWZOkbtyTlUIgveOeQBMAJvBBl3XZTo5T1kpo9dp/JR93eT6V';
            script.crossOrigin = 'anonymous';
            script.onload = () => startHubConnection(token);
            document.head.appendChild(script);
        } else {
            startHubConnection(token);
        }
    }

    let notifHubConnection = null;
    function startHubConnection(token) {
        if (notifHubConnection || !window.signalR) return;

        try {
            notifHubConnection = new signalR.HubConnectionBuilder()
                .withUrl('/hubs/chat', { accessTokenFactory: () => token })
                .withAutomaticReconnect([0, 2000, 5000, 10000])
                .build();

            notifHubConnection.on('ReceiveNotification', (notif) => {
                if (notif && notif.id && window.LoopPushNotifications && typeof window.LoopPushNotifications.markSeen === 'function') {
                    window.LoopPushNotifications.markSeen(notif.id);
                }
                showInAppToast(notif);
                loadGlobalNotifications();
            });

            notifHubConnection.onreconnecting(() => {
                window.__loopSignalRConnected = false;
            });
            notifHubConnection.onreconnected(() => {
                window.__loopSignalRConnected = true;
            });
            notifHubConnection.onclose(() => {
                window.__loopSignalRConnected = false;
            });

            notifHubConnection.start()
                .then(() => {
                    window.__loopSignalRConnected = true;
                })
                .catch(() => {
                    window.__loopSignalRConnected = false;
                });
        } catch(e) {}
    }

    function showInAppToast(notif) {
        if (!notif) return;
        const safeTitle = String(notif.title || 'Сповіщення');
        const safeMessage = String(notif.message || '');

        if (window.LoopToast && window.LoopToast.info) {
            window.LoopToast.info(`${safeTitle}: ${safeMessage}`);
            return;
        }

        const toast = document.createElement('div');
        toast.style.cssText = 'position: fixed; bottom: 24px; right: 24px; background: var(--surface); color: var(--text-main); border: 1.5px solid var(--border-color); border-left: 4px solid #10b981; border-radius: 12px; padding: 12px 18px; box-shadow: 0 10px 30px rgba(0,0,0,0.25); z-index: 9999; display: flex; align-items: center; gap: 10px; font-size: 0.9rem; font-weight: 600; cursor: pointer; transition: 0.3s; transform: translateY(20px); opacity: 0;';

        const iconSpan = document.createElement('span');
        iconSpan.style.cssText = 'display:inline-flex;color:#10b981;';
        iconSpan.innerHTML = '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M6 8a6 6 0 0 1 12 0c0 7 3 9 3 9H3s3-2 3-9"/><path d="M10.3 21a1.94 1.94 0 0 0 3.4 0"/></svg>';

        const textWrap = document.createElement('div');
        const titleEl = document.createElement('div');
        titleEl.style.cssText = 'font-size: 0.85rem; font-weight: 800;';
        titleEl.textContent = safeTitle;

        const msgEl = document.createElement('div');
        msgEl.style.cssText = 'font-size: 0.78rem; color: var(--text-muted); font-weight: 400;';
        msgEl.textContent = safeMessage;

        textWrap.appendChild(titleEl);
        textWrap.appendChild(msgEl);
        toast.appendChild(iconSpan);
        toast.appendChild(textWrap);
        document.body.appendChild(toast);

        setTimeout(() => {
            toast.style.transform = 'translateY(0)';
            toast.style.opacity = '1';
        }, 10);

        const safeLink = window.loopSafeUrl(notif.link, '');
        toast.addEventListener('click', () => {
            if (safeLink && safeLink !== '#') window.location.href = safeLink;
            toast.remove();
        });

        setTimeout(() => {
            toast.style.transform = 'translateY(20px)';
            toast.style.opacity = '0';
            setTimeout(() => toast.remove(), 300);
        }, 5000);
    }

    // ==========================================
    // 📱 АДАПТИВНИЙ МОБІЛЬНИЙ ФУТЕР (АКОРДЕОН ЗІ СТРІЛКАМИ)
    // ==========================================
    window.toggleFooterCol = function(elem) {
        if (!elem) return;
        const col = elem.closest('.footer-col');
        if (col && window.innerWidth <= 768) {
            col.classList.toggle('open');
        }
    };

    function initFooterAccordions() {
        const footerCols = document.querySelectorAll('footer .footer-col');
        footerCols.forEach(col => {
            const h4 = col.querySelector('h4');
            if (!h4) return; // Пропускаємо колонку з логотипом та описом

            col.classList.add('footer-accordion', 'has-accordion');

            // Знаходимо або створюємо шапку акордеона
            let header = col.querySelector('.footer-col-header');
            if (!header) {
                header = document.createElement('div');
                header.className = 'footer-col-header';
                h4.parentNode.insertBefore(header, h4);
                header.appendChild(h4);

                const chevron = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
                chevron.setAttribute('class', 'footer-chevron');
                chevron.setAttribute('width', '16');
                chevron.setAttribute('height', '16');
                chevron.setAttribute('viewBox', '0 0 24 24');
                chevron.setAttribute('fill', 'none');
                chevron.setAttribute('stroke', 'currentColor');
                chevron.setAttribute('stroke-width', '2.2');
                chevron.setAttribute('stroke-linecap', 'round');
                chevron.setAttribute('stroke-linejoin', 'round');
                chevron.innerHTML = '<polyline points="6 9 12 15 18 9"></polyline>';
                header.appendChild(chevron);
            } else if (!header.querySelector('.footer-chevron')) {
                const chevron = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
                chevron.setAttribute('class', 'footer-chevron');
                chevron.setAttribute('width', '16');
                chevron.setAttribute('height', '16');
                chevron.setAttribute('viewBox', '0 0 24 24');
                chevron.setAttribute('fill', 'none');
                chevron.setAttribute('stroke', 'currentColor');
                chevron.setAttribute('stroke-width', '2.2');
                chevron.setAttribute('stroke-linecap', 'round');
                chevron.setAttribute('stroke-linejoin', 'round');
                chevron.innerHTML = '<polyline points="6 9 12 15 18 9"></polyline>';
                header.appendChild(chevron);
            }

            // Знаходимо або створюємо тіло акордеона для підпунктів
            let body = col.querySelector('.footer-col-body');
            if (!body) {
                body = document.createElement('div');
                body.className = 'footer-col-body';
                const itemsToMove = Array.from(col.children).filter(child => child !== header && child !== h4);
                itemsToMove.forEach(item => body.appendChild(item));
                col.appendChild(body);
            }

            // Навішуємо слухач події на шапку
            if (!header.__footerBound) {
                header.__footerBound = true;
                header.addEventListener('click', (e) => {
                    if (window.innerWidth <= 768) {
                        e.preventDefault();
                        col.classList.toggle('open');
                    }
                });
            }
        });
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', () => {
            initResponsiveNav();
            checkSiteAnnouncement();
            setupNotificationCenter();
            syncSubscriptionLogoBadges();
            initFooterAccordions();
        });
    } else {
        initResponsiveNav();
        checkSiteAnnouncement();
        setupNotificationCenter();
        syncSubscriptionLogoBadges();
        initFooterAccordions();
    }

    window.addEventListener('resize', () => {
        if (window.innerWidth > 768) {
            document.querySelectorAll('footer .footer-col.open').forEach(col => col.classList.remove('open'));
        }
    });

})();
