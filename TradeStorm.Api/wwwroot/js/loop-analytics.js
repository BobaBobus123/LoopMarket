/**
 * LoopMarket Analytics & Tracking Engine (GA4 + Meta Pixel + UTM Capture)
 * ======================================================================
 * Забезпечує централізований збір аналітики для Google Analytics 4 та Meta Pixel (Facebook/Instagram),
 * а також автоматично зберігає UTM-мітки переходів із реклами (Instagram, TikTok, Telegram тощо).
 */

(function (window, document) {
    'use strict';

    // =========================================================================
    // 1. КОНФІГУРАЦІЯ (Вкажіть тут ваші реальні ID після реєстрації в кабінетах)
    // =========================================================================
    const CONFIG = {
        // Ідентифікатор Google Analytics 4 (знайдіть в analytics.google.com -> Потоки даних)
        // Замініть 'G-XXXXXXXXXX' на ваш реальний ID, наприклад 'G-A1B2C3D4E5'
        gaMeasurementId: window.LOOP_GA_ID || 'G-T7SJR1T0X3',

        // Ідентифікатор Meta Pixel (знайдіть у business.facebook.com -> Events Manager)
        // Замініть '123456789012345' на ваш числовий Pixel ID
        metaPixelId: window.LOOP_PIXEL_ID || '28975050625471033',

        // Увімкнути режим налагодження у консолі браузера (F12)
        debug: true
    };

    const isPlaceholder = (id) => !id || id.includes('XXXX') || id === '123456789012345';

    // =========================================================================
    // 2. АВТОМАТИЧНИЙ ПЕРЕХВАТ ТА ЗБЕРЕЖЕННЯ UTM-МІТОК
    // =========================================================================
    function captureUtmParams() {
        try {
            const urlParams = new URLSearchParams(window.location.search);
            const utmKeys = ['utm_source', 'utm_medium', 'utm_campaign', 'utm_term', 'utm_content', 'gclid', 'fbclid', 'ref'];
            const utmData = {};
            let hasUtm = false;

            utmKeys.forEach(key => {
                if (urlParams.has(key)) {
                    utmData[key] = urlParams.get(key);
                    hasUtm = true;
                }
            });

            if (hasUtm) {
                utmData.timestamp = new Date().toISOString();
                utmData.landing_page = window.location.pathname;

                // Зберігаємо сесійні мітки (поточний візит)
                sessionStorage.setItem('loop_utm_session', JSON.stringify(utmData));

                // Зберігаємо перше джерело залучення (First Touch Attribution)
                if (!localStorage.getItem('loop_utm_first_touch')) {
                    localStorage.setItem('loop_utm_first_touch', JSON.stringify(utmData));
                }

                if (CONFIG.debug) {
                    console.log('🎯 [LoopAnalytics] Зафіксовано рекламні UTM-мітки:', utmData);
                }
            }
        } catch (e) {
            console.warn('Не вдалося зберегти UTM-мітки:', e);
        }
    }

    // =========================================================================
    // 3. ІНІЦІАЛІЗАЦІЯ GOOGLE ANALYTICS 4
    // =========================================================================
    function initGoogleAnalytics() {
        if (isPlaceholder(CONFIG.gaMeasurementId)) {
            if (CONFIG.debug) {
                console.info('ℹ️ [LoopAnalytics] GA4 ID ще не вказано (використовується заглушка G-XXXXXXXXXX). Зовнішній скрипт Google не завантажується.');
            }
            return;
        }

        try {
            const script = document.createElement('script');
            script.async = true;
            script.src = 'https://www.googletagmanager.com/gtag/js?id=' + encodeURIComponent(CONFIG.gaMeasurementId);
            document.head.appendChild(script);

            window.dataLayer = window.dataLayer || [];
            function gtag() { window.dataLayer.push(arguments); }
            window.gtag = gtag;

            gtag('js', new Date());
            gtag('config', CONFIG.gaMeasurementId, {
                send_page_view: true,
                cookie_flags: 'SameSite=None;Secure'
            });

            if (CONFIG.debug) console.log('✅ [LoopAnalytics] Google Analytics 4 успішно активовано:', CONFIG.gaMeasurementId);
        } catch (e) {
            console.error('Помилка ініціалізації GA4:', e);
        }
    }

    // =========================================================================
    // 4. ІНІЦІАЛІЗАЦІЯ META PIXEL (FACEBOOK & INSTAGRAM)
    // =========================================================================
    function initMetaPixel() {
        if (isPlaceholder(CONFIG.metaPixelId)) {
            if (CONFIG.debug) {
                console.info('ℹ️ [LoopAnalytics] Meta Pixel ID ще не вказано (заглушка). Зовнішній скрипт Meta не завантажується.');
            }
            return;
        }

        try {
            !function (f, b, e, v, n, t, s) {
                if (f.fbq) return; n = f.fbq = function () {
                    n.callMethod ? n.callMethod.apply(n, arguments) : n.queue.push(arguments);
                };
                if (!f._fbq) f._fbq = n; n.push = n; n.loaded = !0; n.version = '2.0';
                n.queue = []; t = b.createElement(e); t.async = !0;
                t.src = v; s = b.getElementsByTagName(e)[0];
                s.parentNode.insertBefore(t, s);
            }(window, document, 'script', 'https://connect.facebook.net/en_US/fbevents.js');

            window.fbq('init', CONFIG.metaPixelId);
            window.fbq('track', 'PageView');

            if (CONFIG.debug) console.log('✅ [LoopAnalytics] Meta Pixel успішно активовано:', CONFIG.metaPixelId);
        } catch (e) {
            console.error('Помилка ініціалізації Meta Pixel:', e);
        }
    }

    // =========================================================================
    // 5. УНІВЕРСАЛЬНИЙ ОБ'ЄКТ ТРЕКІНГУ ЦІЛЬОВИХ ДІЙ (EVENTS)
    // =========================================================================
    const LoopAnalytics = {
        config: CONFIG,

        /** Отримати поточні збережені UTM-мітки користувача */
        getUtmData: function () {
            try {
                const session = sessionStorage.getItem('loop_utm_session');
                if (session) return JSON.parse(session);
                const first = localStorage.getItem('loop_utm_first_touch');
                if (first) return JSON.parse(first);
            } catch (e) { }
            return null;
        },

        /** Перегляд сторінки (PageView) */
        pageView: function (title, path) {
            const pagePath = path || window.location.pathname;
            const pageTitle = title || document.title;

            if (window.gtag && !isPlaceholder(CONFIG.gaMeasurementId)) {
                window.gtag('event', 'page_view', {
                    page_title: pageTitle,
                    page_path: pagePath
                });
            }
            if (window.fbq && !isPlaceholder(CONFIG.metaPixelId)) {
                window.fbq('track', 'PageView');
            }
            if (CONFIG.debug) {
                console.log(`📊 [Analytics] PageView: ${pageTitle} (${pagePath})`);
            }
        },

        /** Перегляд картки товару/послуги (ViewContent) */
        viewItem: function (item) {
            if (!item) return;
            const payload = {
                id: item.id || '',
                name: item.title || item.name || '',
                category: item.category || item.categoryName || 'General',
                price: parseFloat(item.price) || 0,
                currency: 'UAH'
            };

            // Google Analytics 4
            if (window.gtag && !isPlaceholder(CONFIG.gaMeasurementId)) {
                window.gtag('event', 'view_item', {
                    currency: 'UAH',
                    value: payload.price,
                    items: [{
                        item_id: String(payload.id),
                        item_name: payload.name,
                        item_category: payload.category,
                        price: payload.price
                    }]
                });
            }

            // Meta Pixel (Facebook/Instagram)
            if (window.fbq && !isPlaceholder(CONFIG.metaPixelId)) {
                window.fbq('track', 'ViewContent', {
                    content_name: payload.name,
                    content_category: payload.category,
                    content_ids: [String(payload.id)],
                    content_type: 'product',
                    value: payload.price,
                    currency: 'UAH'
                });
            }

            if (CONFIG.debug) {
                console.log('🔍 [Analytics] ViewContent:', payload);
            }
        },

        /** Успішна реєстрація нового акаунта (CompleteRegistration) */
        signUp: function (method) {
            const authMethod = method || 'phone';
            const utm = LoopAnalytics.getUtmData();

            if (window.gtag && !isPlaceholder(CONFIG.gaMeasurementId)) {
                window.gtag('event', 'sign_up', {
                    method: authMethod,
                    source: utm?.utm_source || 'organic'
                });
            }

            if (window.fbq && !isPlaceholder(CONFIG.metaPixelId)) {
                window.fbq('track', 'CompleteRegistration', {
                    status: 'success',
                    method: authMethod
                });
            }

            if (CONFIG.debug) {
                console.log(`🎉 [Analytics] CompleteRegistration (${authMethod})`, utm);
            }
        },

        /** Початок оформлення замовлення (InitiateCheckout) */
        beginCheckout: function (order) {
            const val = parseFloat(order?.price || order?.totalPrice || 0);

            if (window.gtag && !isPlaceholder(CONFIG.gaMeasurementId)) {
                window.gtag('event', 'begin_checkout', {
                    currency: 'UAH',
                    value: val,
                    items: order?.title ? [{ item_name: order.title, price: val }] : []
                });
            }

            if (window.fbq && !isPlaceholder(CONFIG.metaPixelId)) {
                window.fbq('track', 'InitiateCheckout', {
                    value: val,
                    currency: 'UAH',
                    content_name: order?.title || 'Товар LoopMarket'
                });
            }

            if (CONFIG.debug) {
                console.log('🛒 [Analytics] InitiateCheckout:', order);
            }
        },

        /** Завершення покупки / замовлення (Purchase) */
        purchase: function (order) {
            const val = parseFloat(order?.price || order?.totalPrice || 0);
            const orderCode = order?.orderCode || order?.id || ('LP-' + Date.now());

            if (window.gtag && !isPlaceholder(CONFIG.gaMeasurementId)) {
                window.gtag('event', 'purchase', {
                    transaction_id: String(orderCode),
                    value: val,
                    currency: 'UAH',
                    items: order?.title ? [{ item_name: order.title, price: val }] : []
                });
            }

            if (window.fbq && !isPlaceholder(CONFIG.metaPixelId)) {
                window.fbq('track', 'Purchase', {
                    value: val,
                    currency: 'UAH',
                    content_name: order?.title || 'Замовлення',
                    order_id: String(orderCode)
                });
            }

            if (CONFIG.debug) {
                console.log('💰 [Analytics] Purchase:', orderCode, val, '₴');
            }
        },

        /** Звернення до служби підтримки (Contact) */
        contactSupport: function (channel) {
            const ch = channel || 'chat';

            if (window.gtag && !isPlaceholder(CONFIG.gaMeasurementId)) {
                window.gtag('event', 'contact', { method: ch });
            }
            if (window.fbq && !isPlaceholder(CONFIG.metaPixelId)) {
                window.fbq('track', 'Contact');
            }
            if (CONFIG.debug) {
                console.log(`💬 [Analytics] ContactSupport (${ch})`);
            }
        },

        /** Опубліковано нове оголошення (Lead / Custom) */
        createListing: function (listing) {
            if (window.gtag && !isPlaceholder(CONFIG.gaMeasurementId)) {
                window.gtag('event', 'create_listing', {
                    category: listing?.category || '',
                    price: parseFloat(listing?.price) || 0
                });
            }
            if (window.fbq && !isPlaceholder(CONFIG.metaPixelId)) {
                window.fbq('trackCustom', 'CreateListing', {
                    category: listing?.category || '',
                    price: parseFloat(listing?.price) || 0
                });
            }
            if (CONFIG.debug) {
                console.log('📦 [Analytics] CreateListing:', listing);
            }
        }
    };

    // Автоматичний запуск
    captureUtmParams();
    initGoogleAnalytics();
    initMetaPixel();

    window.LoopAnalytics = LoopAnalytics;

})(window, document);
