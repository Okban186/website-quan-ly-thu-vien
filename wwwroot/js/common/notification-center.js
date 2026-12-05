(function () {
    const POLL_INTERVAL_MS = 60_000;

    const TYPE_MAP = {
        BROADCAST: { label: 'Thông báo thư viện', cls: 'bg-amber-100 text-amber-800' },
        SYSTEM: { label: 'Hệ thống', cls: 'bg-slate-100 text-slate-700' },
        BORROW: { label: 'Mượn / Trả', cls: 'bg-blue-100 text-blue-800' },
        LOAN_REMINDER: { label: 'Nhắc hạn trả sách', cls: 'bg-orange-100 text-orange-800' },
        LOAN_RENEWAL: { label: 'Gia hạn mượn', cls: 'bg-sky-100 text-sky-800' },
        CARD: { label: 'Thẻ thư viện', cls: 'bg-emerald-100 text-emerald-800' },
        CARD_REMINDER: { label: 'Nhắc hạn thẻ', cls: 'bg-teal-100 text-teal-800' },
        PAYMENT: { label: 'Thanh toán / Phạt', cls: 'bg-rose-100 text-rose-800' }
    };

    function escapeHtml(str) {
        return String(str ?? '')
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;')
            .replace(/'/g, '&#39;');
    }

    function stripMarkdownFallback(md) {
        return String(md ?? '')
            .replace(/^#{1,6}\s+/gm, '')
            .replace(/(\*\*|__|\*|_|`)/g, '')
            .replace(/\[([^\]]+)\]\([^)]+\)/g, '$1')
            .replace(/\s+/g, ' ')
            .trim();
    }

    function isSafeInternalUrl(url) {
        return typeof url === 'string' && url.startsWith('/') && !url.startsWith('//') && !url.startsWith('/\\');
    }

    function typeBadge(type, serverLabel) {
        const key = (type || '').trim().toUpperCase();
        if (TYPE_MAP[key]) return TYPE_MAP[key];
        return { label: serverLabel || 'Thông báo', cls: 'bg-slate-100 text-slate-700' };
    }

    function formatRelativeTime(iso) {
        if (!iso) return '';
        const date = new Date(iso);
        const diffSec = Math.floor((Date.now() - date.getTime()) / 1000);
        if (diffSec < 60) return 'Vừa xong';
        const diffMin = Math.floor(diffSec / 60);
        if (diffMin < 60) return `${diffMin} phút trước`;
        const diffHour = Math.floor(diffMin / 60);
        if (diffHour < 24) return `${diffHour} giờ trước`;
        const diffDay = Math.floor(diffHour / 24);
        if (diffDay < 7) return `${diffDay} ngày trước`;
        return date.toLocaleDateString('vi-VN');
    }

    function formatDateTime(iso) {
        if (!iso) return '';
        return new Date(iso).toLocaleString('vi-VN', {
            hour: '2-digit',
            minute: '2-digit',
            day: '2-digit',
            month: '2-digit',
            year: 'numeric'
        });
    }

    function renderSpinner(text = 'Đang tải...', size = 'md') {
        const dim = size === 'sm' ? 'w-5 h-5' : 'w-7 h-7';
        const pad = size === 'sm' ? 'py-7' : 'py-12';
        return `
            <div class="${pad} flex flex-col items-center justify-center gap-2.5 text-slate-400">
                <svg class="${dim} animate-spin text-[#1e3a5f]" viewBox="0 0 24 24" fill="none" aria-hidden="true">
                    <circle class="opacity-20" cx="12" cy="12" r="10" stroke="currentColor" stroke-width="3"></circle>
                    <path class="opacity-90" fill="currentColor"
                          d="M4 12a8 8 0 018-8V1C5.925 1 1 5.925 1 12h3z"></path>
                </svg>
                ${text ? `<span class="text-xs font-medium text-slate-500">${escapeHtml(text)}</span>` : ''}
            </div>
        `;
    }

    function setButtonLoading(btn, isLoading, loadingText) {
        if (!btn) return;
        if (isLoading) {
            if (!btn.dataset.originalHtml) {
                btn.dataset.originalHtml = btn.innerHTML;
            }
            btn.disabled = true;
            btn.classList.add('opacity-70', 'cursor-not-allowed');
            btn.innerHTML = `
                <span class="inline-flex items-center gap-1.5">
                    <svg class="w-3.5 h-3.5 animate-spin" viewBox="0 0 24 24" fill="none" aria-hidden="true">
                        <circle class="opacity-25" cx="12" cy="12" r="10" stroke="currentColor" stroke-width="3"></circle>
                        <path class="opacity-90" fill="currentColor"
                              d="M4 12a8 8 0 018-8V1C5.925 1 1 5.925 1 12h3z"></path>
                    </svg>
                    <span>${escapeHtml(loadingText || 'Đang xử lý...')}</span>
                </span>
            `;
        } else {
            btn.disabled = false;
            btn.classList.remove('opacity-70', 'cursor-not-allowed');
            if (btn.dataset.originalHtml) {
                btn.innerHTML = btn.dataset.originalHtml;
            }
        }
    }

    // Gọi qua apiClient.private để mang đầy đủ auth/cookie và đợi DB cập nhật xong trước khi chuyển trang
    async function markReadSafe(id) {
        if (!id) return;
        try {
            await Promise.race([
                apiClient.private.post(API.private.notifications.markRead(id)),
                new Promise((resolve) => setTimeout(resolve, 1200))
            ]);
        } catch (err) {
            console.error('[Notification] Lỗi đánh dấu đã đọc:', err);
        }
    }

    window.NotificationUI = {
        typeBadge,
        formatRelativeTime,
        formatDateTime,
        escapeHtml,
        stripMarkdownFallback,
        isSafeInternalUrl,
        markReadSafe,
        renderSpinner,
        setButtonLoading
    };

    function initHeaderBell() {
        const containerEl = document.getElementById('notif-container');
        const toggleBtn = document.getElementById('btn-notifications-toggle');
        const menuEl = document.getElementById('notif-menu');
        const listEl = document.getElementById('notif-list');
        const emptyEl = document.getElementById('notif-empty');
        const dotBadge = document.getElementById('notif-badge');
        const countBadge = document.getElementById('notif-count-badge');
        const markAllBtn = document.getElementById('btn-mark-read');

        if (!toggleBtn || !menuEl || !listEl) return;

        const rawInitialUnread = containerEl?.dataset.initialUnread;
        const hasSsrUnread = rawInitialUnread !== undefined && rawInitialUnread !== '';
        let unreadCount = hasSsrUnread ? (Number(rawInitialUnread) || 0) : 0;
        let isLoadingList = false;

        function updateUnreadUI(count) {
            unreadCount = Math.max(0, Number(count) || 0);
            if (containerEl) {
                containerEl.dataset.initialUnread = String(unreadCount);
            }

            if (dotBadge) {
                dotBadge.textContent = unreadCount > 99 ? '99+' : String(unreadCount);
                dotBadge.classList.toggle('hidden', unreadCount === 0);
                dotBadge.classList.toggle('flex', unreadCount > 0);
            }
            if (countBadge) {
                countBadge.textContent = `${unreadCount} mới`;
                countBadge.classList.toggle('hidden', unreadCount === 0);
            }
            if (markAllBtn) {
                markAllBtn.classList.toggle('hidden', unreadCount === 0);
            }
        }

        async function fetchUnreadCount(force = false) {
            if (!force && document.visibilityState === 'hidden') return;
            try {
                const res = await apiClient.private.get(API.private.notifications.unreadCount, {
                    params: { _t: Date.now() }
                });
                if (!res.ok) return;
                const data = await res.json();
                updateUnreadUI(data.unreadCount);
            } catch (err) {
                console.error('[Notification] Lỗi gọi unread-count:', err);
            }
        }

        async function loadDropdownNotifications() {
            if (isLoadingList) return;
            isLoadingList = true;

            emptyEl?.classList.add('hidden');
            listEl.innerHTML = renderSpinner('Đang tải thông báo...', 'sm');

            try {
                const res = await apiClient.private.get(API.private.notifications.mine, {
                    params: { page: 1, pageSize: 8, _t: Date.now() }
                });
                if (!res.ok) throw new Error('Không thể tải thông báo.');
                const data = await res.json();
                const items = data.items || [];

                if (items.length === 0) {
                    listEl.innerHTML = '';
                    emptyEl?.classList.remove('hidden');
                    return;
                }

                emptyEl?.classList.add('hidden');
                listEl.innerHTML = items.map(item => {
                    const badge = typeBadge(item.notificationType, item.notificationTypeLabel);
                    const unreadBg = item.isRead ? 'bg-white' : 'bg-blue-50/50';
                    const dot = item.isRead ? '' : '<span data-unread-dot class="w-2 h-2 rounded-full bg-[#1e3a5f] shrink-0 mt-1.5"></span>';
                    const detailUrl = `/notifications/detail/${item.id}`;
                    const hasAction = isSafeInternalUrl(item.actionUrl);
                    const preview = item.messagePreview || stripMarkdownFallback(item.message);

                    return `
                        <div data-notif-id="${item.id}"
                             data-is-read="${item.isRead}"
                             data-detail-url="${detailUrl}"
                             class="notif-dropdown-item cursor-pointer px-4 py-3 hover:bg-slate-50 transition-colors flex items-start gap-2.5 ${unreadBg}">
                            ${dot}
                            <div class="min-w-0 flex-1">
                                <div class="flex items-center justify-between gap-2">
                                    <span class="px-1.5 py-0.5 rounded text-[10px] font-semibold ${badge.cls}">${escapeHtml(badge.label)}</span>
                                    <span class="text-[10px] text-slate-400 shrink-0">${formatRelativeTime(item.createdAt)}</span>
                                </div>
                                <p class="text-xs font-semibold text-slate-800 mt-1 line-clamp-1">${escapeHtml(item.title)}</p>
                                <p class="text-xs text-slate-500 mt-0.5 line-clamp-2">${escapeHtml(preview)}</p>
                                ${hasAction ? `
                                    <div class="mt-2">
                                        <a href="${escapeHtml(item.actionUrl)}"
                                           data-direct-action="true"
                                           class="inline-flex items-center gap-1 text-[11px] font-semibold text-[#1e3a5f] hover:underline">
                                            <span>Đi tới trang liên quan</span>
                                            <span>→</span>
                                        </a>
                                    </div>
                                ` : ''}
                            </div>
                        </div>
                    `;
                }).join('');
            } catch (err) {
                console.error('[Notification] Lỗi tải dropdown thông báo:', err);
                listEl.innerHTML = '<div class="py-6 text-center text-xs text-rose-500">Không thể tải thông báo.</div>';
            } finally {
                isLoadingList = false;
            }
        }

        function markDropdownCardReadUI(card) {
            card.dataset.isRead = 'true';
            card.classList.remove('bg-blue-50/50');
            card.classList.add('bg-white');
            card.querySelector('[data-unread-dot]')?.remove();
        }

        toggleBtn.addEventListener('click', () => {
            requestAnimationFrame(() => {
                if (!menuEl.classList.contains('hidden')) {
                    loadDropdownNotifications();
                    fetchUnreadCount(true);
                }
            });
        });

        listEl.addEventListener('click', async (e) => {
            const card = e.target.closest('.notif-dropdown-item');
            if (!card || card.dataset.navigating === 'true') return;

            const id = card.dataset.notifId;
            const isRead = card.dataset.isRead === 'true';
            const directLink = e.target.closest('a[data-direct-action="true"]');

            if (directLink && (e.ctrlKey || e.metaKey || e.shiftKey)) {
                if (!isRead) {
                    markDropdownCardReadUI(card);
                    updateUnreadUI(unreadCount - 1);
                    markReadSafe(id);
                }
                return;
            }

            e.preventDefault();
            card.dataset.navigating = 'true';
            const targetUrl = directLink ? directLink.getAttribute('href') : card.dataset.detailUrl;

            if (!isRead) {
                markDropdownCardReadUI(card);
                updateUnreadUI(unreadCount - 1);
                await markReadSafe(id);
            }

            delete card.dataset.navigating;
            window.location.href = targetUrl;
        });

        markAllBtn?.addEventListener('click', async (e) => {
            e.stopPropagation();
            setButtonLoading(markAllBtn, true, 'Đang cập nhật...');
            try {
                const res = await apiClient.private.post(API.private.notifications.markAllRead);
                if (!res.ok) return;
                updateUnreadUI(0);
                await loadDropdownNotifications();
            } catch (err) {
                console.error('[Notification] Lỗi đánh dấu đã đọc tất cả:', err);
            } finally {
                setButtonLoading(markAllBtn, false);
            }
        });

        window.addEventListener('notifications:read-one', () => {
            updateUnreadUI(unreadCount - 1);
        });

        window.addEventListener('notifications:changed', () => {
            fetchUnreadCount(true);
        });

        // Đồng bộ UI ngay theo số SSR (gỡ hidden nếu > 0); chỉ gọi API bù khi SSR không đọc được userId
        if (hasSsrUnread) {
            updateUnreadUI(unreadCount);
        } else {
            fetchUnreadCount(true);
        }

        setInterval(() => fetchUnreadCount(false), POLL_INTERVAL_MS);

        document.addEventListener('visibilitychange', () => {
            if (document.visibilityState === 'visible') {
                fetchUnreadCount(true);
            }
        });

        window.addEventListener('pageshow', (e) => {
            const navType = performance.getEntriesByType?.('navigation')?.[0]?.type;
            if (e.persisted || navType === 'back_forward') {
                fetchUnreadCount(true);
            }
        });
    }

    document.addEventListener('DOMContentLoaded', initHeaderBell);
})();