const DEFAULT_CHARGE_TAB = 'UNPAID';
const CHARGE_POLL_INTERVAL_MS = 15000; // Đổi thành 60000 nếu muốn 60 giây

const chargeState = {
    tabs: {
        UNPAID: { items: [], page: 1, hasMore: true, initialized: false, isLoading: false, requestSeq: 0 },
        PAID: { items: [], page: 1, hasMore: true, initialized: false, isLoading: false, requestSeq: 0 }
    },
    summary: { totalUnpaid: 0, unpaidCount: 0, totalPaid: 0, paidCount: 0 },
    activeTab: DEFAULT_CHARGE_TAB,
    pageSize: 10,
    selectedIds: new Set(),
    selectAllMode: true,
    pendingPayChargeIds: [],
    pendingPayAll: false,
    isCreatingPayment: false
};

const chargePaymentWatch = {
    pollTimer: null,
    countdownTimer: null,
    channel: null,
    activeTransactionCode: null,
    isCompleted: false,
    paymentTab: null
};

function notify(msg, type = 'error') {
    if (typeof showToast === 'function') showToast(msg, type);
    else alert(msg);
}

function escapeHtml(str) {
    return String(str ?? '')
        .replace(/&/g, '&')
        .replace(/</g, '<')
        .replace(/>/g, '>')
        .replace(/"/g, '"')
        .replace(/'/g, '&#039;');
}

function parseUtcMs(value) {
    if (!value) return NaN;
    if (typeof value === 'string' && !/(Z|[+-]\d{2}:\d{2})$/i.test(value)) {
        return new Date(`${value}Z`).getTime();
    }
    return new Date(value).getTime();
}

function formatToVietnamTime(utcDateString) {
    if (!utcDateString) return 'N/A';
    const normalizedStr = utcDateString.endsWith('Z') || utcDateString.includes('+')
        ? utcDateString
        : utcDateString + 'Z';
    try {
        return new Date(normalizedStr).toLocaleString('vi-VN', {
            timeZone: 'Asia/Ho_Chi_Minh',
            day: '2-digit',
            month: '2-digit',
            year: 'numeric',
            hour: '2-digit',
            minute: '2-digit',
            hour12: false
        });
    } catch {
        return utcDateString;
    }
}

function formatCurrency(amount) {
    return Number(amount || 0).toLocaleString('vi-VN') + 'đ';
}

function isUnpaidStatus(status) {
    return (status || '').toUpperCase() === 'UNPAID';
}

function toggleSpinner(show) {
    const spinner = document.getElementById('loading-spinner');
    if (!spinner) return;
    spinner.classList.toggle('hidden', !show);
    spinner.classList.toggle('flex', show);
}

function resetVnpayButton() {
    chargeState.isCreatingPayment = false;
    const btn = document.getElementById('btn-confirm-vnpay');
    if (!btn) return;
    btn.disabled = false;
    btn.innerHTML = '<i class="fa-solid fa-credit-card"></i><span>Tiếp tục với VNPAY</span>';
}

// ==================== TẢI & HIỂN THỊ DANH SÁCH PHÍ PHẠT ====================

async function loadCharges(reset = false, tabOverride = null) {
    const targetTab = tabOverride || chargeState.activeTab;
    const tabState = chargeState.tabs[targetTab];
    if (!tabState) return;
    if (tabState.isLoading && !reset) return;
    if (!reset && !tabState.hasMore) return;

    const reqSeq = ++tabState.requestSeq;

    if (reset) {
        tabState.page = 1;
        tabState.items = [];
        tabState.hasMore = true;
        tabState.initialized = false;
        if (targetTab === 'UNPAID') {
            chargeState.selectedIds.clear();
            chargeState.selectAllMode = true;
        }
        if (chargeState.activeTab === targetTab) {
            document.getElementById('charges-list-container').innerHTML = '';
            document.getElementById('end-of-list-msg').classList.add('hidden');
            document.getElementById('empty-state').classList.add('hidden');
            updateSelectionToolbar();
        }
    }

    tabState.isLoading = true;
    if (chargeState.activeTab === targetTab) toggleSpinner(true);

    try {
        const params = new URLSearchParams({
            status: targetTab,
            page: String(tabState.page),
            pageSize: String(chargeState.pageSize),
            _t: String(Date.now())
        });

        const url = `/api/charges/mine?${params.toString()}`;
        const response = (typeof apiClient !== 'undefined' && apiClient?.private?.get)
            ? await apiClient.private.get(url)
            : await fetch(url, {
                method: 'GET',
                cache: 'no-store',
                headers: { Accept: 'application/json' }
            });

        if (reqSeq !== tabState.requestSeq) return;

        if (!response.ok) {
            const errData = await response.json().catch(() => null);
            throw new Error(errData?.detail || errData?.message || 'Không thể tải danh sách phí phạt.');
        }

        const data = await response.json();
        if (reqSeq !== tabState.requestSeq) return;

        if (data.summary) {
            chargeState.summary = data.summary;
            updateSummaryUI();
        }

        const paged = data.charges || {};
        const newItems = paged.items || paged.data || [];
        const totalCount = paged.totalCount ?? paged.totalItems ?? 0;

        tabState.items.push(...newItems);
        tabState.initialized = true;

        if (targetTab === 'UNPAID' && chargeState.selectAllMode) {
            newItems.forEach(item => {
                if (isUnpaidStatus(item.status)) {
                    chargeState.selectedIds.add(item.id);
                }
            });
        }

        if (newItems.length < chargeState.pageSize || (totalCount > 0 && tabState.items.length >= totalCount)) {
            tabState.hasMore = false;
        } else {
            tabState.page += 1;
        }

        if (chargeState.activeTab === targetTab) {
            renderNewItems(newItems);
            document.getElementById('empty-state').classList.toggle('hidden', tabState.items.length > 0);
            document.getElementById('end-of-list-msg').classList.toggle('hidden', tabState.hasMore || tabState.items.length === 0);
            updateSelectionToolbar();
        }
    } catch (err) {
        console.error(err);
        if (reqSeq === tabState.requestSeq && chargeState.activeTab === targetTab) {
            notify(err.message || 'Không thể tải danh sách phí phạt.', 'error');
            if (tabState.items.length === 0) {
                document.getElementById('charges-list-container').innerHTML = `
                    <div class="bg-white rounded-xl border border-rose-200 p-8 text-center text-xs text-rose-600 shadow-xs">
                        Không thể tải danh sách khoản phí. Vui lòng thử tải lại trang.
                    </div>`;
            }
        }
    } finally {
        if (reqSeq === tabState.requestSeq) {
            tabState.isLoading = false;
            if (chargeState.activeTab === targetTab) toggleSpinner(false);
        }
    }
}

function invalidateAllChargeTabs() {
    ['UNPAID', 'PAID'].forEach(tab => {
        chargeState.tabs[tab].items = [];
        chargeState.tabs[tab].page = 1;
        chargeState.tabs[tab].hasMore = true;
        chargeState.tabs[tab].initialized = false;
    });
    chargeState.selectedIds.clear();
    chargeState.selectAllMode = true;
}

function updateSummaryUI() {
    const s = chargeState.summary;
    const totalUnpaid = Number(s.totalUnpaid || 0);
    const unpaidCount = Number(s.unpaidCount || 0);
    const totalPaid = Number(s.totalPaid || 0);
    const paidCount = Number(s.paidCount || 0);

    document.getElementById('stat-total-unpaid').innerText = formatCurrency(totalUnpaid);
    document.getElementById('stat-unpaid-count').innerText = `(${unpaidCount} khoản)`;
    document.getElementById('stat-total-paid').innerText = formatCurrency(totalPaid);
    document.getElementById('stat-paid-count').innerText = `(${paidCount} khoản)`;

    document.getElementById('badge-unpaid-count').innerText = unpaidCount;
    document.getElementById('badge-paid-count').innerText = paidCount;

    const banner = document.getElementById('unpaid-warning-banner');
    if (totalUnpaid > 0) {
        banner.classList.remove('hidden');
        banner.classList.add('flex');
        document.getElementById('banner-unpaid-count').innerText = unpaidCount;
        document.getElementById('banner-total-unpaid').innerText = formatCurrency(totalUnpaid);
    } else {
        banner.classList.add('hidden');
        banner.classList.remove('flex');
    }
}

function renderNewItems(items) {
    const container = document.getElementById('charges-list-container');
    const fragment = document.createDocumentFragment();

    items.forEach(item => {
        const unpaid = isUnpaidStatus(item.status);
        const checked = unpaid && chargeState.selectedIds.has(item.id);
        const safeId = escapeHtml(item.id);
        const safeTitle = escapeHtml(item.resourceTitle || item.chargeTypeName || 'Khoản phí thư viện');
        const safeType = escapeHtml(item.chargeTypeName || item.chargeTypeCode || 'Phí thư viện');
        const safeDesc = escapeHtml(item.description || 'Phí quy định theo chính sách thư viện.');
        const safeCover = escapeHtml(item.coverUrl || '/images/default-cover.jpg');

        const card = document.createElement('div');
        card.id = `charge-card-${item.id}`;
        card.className = `bg-white rounded-xl border p-4 sm:p-5 flex flex-col sm:flex-row sm:items-center justify-between gap-4 shadow-xs transition-colors ${
            checked ? 'border-[#1e3a5f]/40 bg-blue-50/15' : 'border-slate-200'
        }`;

        card.innerHTML = `
            <div class="flex items-start gap-3.5 sm:gap-4 flex-1">
                ${unpaid ? `
                    <div class="pt-2 sm:pt-1 flex items-center flex-shrink-0">
                        <input type="checkbox"
                               id="checkbox-charge-${safeId}"
                               ${checked ? 'checked' : ''}
                               onchange="handleToggleSelect('${safeId}', this.checked)"
                               class="w-4 h-4 rounded border-slate-300 text-[#1e3a5f] focus:ring-[#1e3a5f] cursor-pointer accent-[#1e3a5f]" />
                    </div>
                ` : ''}

                <img src="${safeCover}" alt="${safeTitle}" onerror="this.src='/images/default-cover.jpg'"
                     class="w-14 h-20 object-cover rounded-lg shadow-xs bg-slate-100 flex-shrink-0" />

                <div class="space-y-1.5 flex-1 min-w-0">
                    <div class="flex flex-wrap items-center gap-2">
                        <h3 class="text-sm font-bold text-slate-900">${safeTitle}</h3>
                        <span class="text-xs font-bold text-rose-600 bg-rose-50 border border-rose-200 px-2 py-0.5 rounded-full">
                            ${formatCurrency(item.amount)}
                        </span>
                        <span class="text-[10px] font-semibold text-slate-500 bg-slate-100 px-2 py-0.5 rounded">
                            ${safeType}
                        </span>
                    </div>

                    <p class="text-xs text-slate-600 leading-relaxed max-w-xl">
                        ${safeDesc}
                    </p>

                    <div class="text-[11px] text-slate-400 pt-1">
                        ${unpaid
                            ? `<span>Ngày ghi nhận: ${formatToVietnamTime(item.createdAt)}</span>`
                            : `<span class="text-emerald-600 font-semibold">Đã thanh toán vào ${formatToVietnamTime(item.paidAt || item.createdAt)}</span>`
                        }
                    </div>
                </div>
            </div>

            <div class="self-end sm:self-center flex-shrink-0">
                ${unpaid
                    ? `<button type="button" onclick="openPaySingle('${safeId}')" class="bg-rose-600 hover:bg-rose-700 text-white px-4 py-2 rounded-lg text-xs font-semibold shadow-xs transition-colors cursor-pointer">
                           Thanh toán
                       </button>`
                    : `<span class="inline-flex items-center gap-1.5 text-xs font-semibold text-emerald-600 bg-emerald-50 border border-emerald-200 px-3 py-1.5 rounded-lg">
                           <i class="fa-regular fa-circle-check"></i>
                           <span>Đã thanh toán</span>
                       </span>`
                }
            </div>
        `;

        fragment.appendChild(card);
    });

    container.appendChild(fragment);
}

// ==================== CHUYỂN TAB & CHỌN NHIỀU KHOẢN ====================

function getChargeTabFromUrl() {
    const tab = (new URLSearchParams(window.location.search).get('tab') || '').toUpperCase();
    return chargeState.tabs[tab] ? tab : DEFAULT_CHARGE_TAB;
}

function switchTab(tab, pushHistory = true) {
    const normalizedTab = (tab || '').toUpperCase();
    if (!chargeState.tabs[normalizedTab] || chargeState.activeTab === normalizedTab) return;

    chargeState.activeTab = normalizedTab;

    const tabs = {
        UNPAID: document.getElementById('tab-unpaid'),
        PAID: document.getElementById('tab-paid')
    };

    Object.entries(tabs).forEach(([key, el]) => {
        if (!el) return;
        if (key === normalizedTab) {
            el.classList.add('border-[#1e3a5f]', 'text-[#1e3a5f]');
            el.classList.remove('border-transparent', 'text-slate-500');
        } else {
            el.classList.remove('border-[#1e3a5f]', 'text-[#1e3a5f]');
            el.classList.add('border-transparent', 'text-slate-500');
        }
    });

    if (pushHistory) {
        const url = new URL(window.location.href);
        url.searchParams.set('tab', normalizedTab);
        const nextUrl = url.pathname + url.search;
        if (nextUrl !== window.location.pathname + window.location.search) {
            window.history.pushState({ tab: normalizedTab }, document.title, nextUrl);
        }
    }

    const currentTabState = chargeState.tabs[normalizedTab];
    toggleSpinner(currentTabState.isLoading);

    if (currentTabState.initialized) {
        document.getElementById('charges-list-container').innerHTML = '';
        renderNewItems(currentTabState.items);
        document.getElementById('empty-state').classList.toggle('hidden', currentTabState.items.length > 0);
        document.getElementById('end-of-list-msg').classList.toggle('hidden', currentTabState.hasMore || currentTabState.items.length === 0);
        updateSelectionToolbar();
    } else {
        loadCharges(true, normalizedTab);
    }
}

function handleToggleSelect(id, isChecked) {
    if (isChecked) {
        chargeState.selectedIds.add(id);
    } else {
        chargeState.selectedIds.delete(id);
        chargeState.selectAllMode = false;
    }

    const card = document.getElementById(`charge-card-${id}`);
    if (card) {
        card.classList.toggle('border-[#1e3a5f]/40', isChecked);
        card.classList.toggle('bg-blue-50/15', isChecked);
        card.classList.toggle('border-slate-200', !isChecked);
    }

    const unpaidItems = chargeState.tabs.UNPAID.items.filter(i => isUnpaidStatus(i.status));
    if (isChecked && unpaidItems.length > 0 && unpaidItems.every(i => chargeState.selectedIds.has(i.id))) {
        chargeState.selectAllMode = true;
    }

    updateSelectionToolbar();
}

function handleToggleSelectAll(isChecked) {
    chargeState.selectAllMode = isChecked;
    const unpaidItems = chargeState.tabs.UNPAID.items.filter(i => isUnpaidStatus(i.status));

    unpaidItems.forEach(item => {
        if (isChecked) {
            chargeState.selectedIds.add(item.id);
        } else {
            chargeState.selectedIds.delete(item.id);
        }

        const cb = document.getElementById(`checkbox-charge-${item.id}`);
        if (cb) cb.checked = isChecked;

        const card = document.getElementById(`charge-card-${item.id}`);
        if (card) {
            card.classList.toggle('border-[#1e3a5f]/40', isChecked);
            card.classList.toggle('bg-blue-50/15', isChecked);
            card.classList.toggle('border-slate-200', !isChecked);
        }
    });

    updateSelectionToolbar();
}

function updateSelectionToolbar() {
    const toolbar = document.getElementById('batch-toolbar');
    const unpaidItems = chargeState.tabs.UNPAID.items.filter(i => isUnpaidStatus(i.status));

    if (unpaidItems.length === 0 || chargeState.activeTab === 'PAID') {
        toolbar.classList.add('hidden');
        toolbar.classList.remove('flex');
        return;
    }

    toolbar.classList.remove('hidden');
    toolbar.classList.add('flex');

    const selectedItems = unpaidItems.filter(i => chargeState.selectedIds.has(i.id));
    const selectedCount = selectedItems.length;
    const totalAmount = selectedItems.reduce((sum, i) => sum + Number(i.amount || 0), 0);

    document.getElementById('checkbox-select-all').checked = selectedCount > 0 && selectedCount === unpaidItems.length;
    document.getElementById('selected-count-label').innerText = selectedCount;
    document.getElementById('loaded-unpaid-count-label').innerText = unpaidItems.length;
    document.getElementById('selected-total-amount').innerText = formatCurrency(totalAmount);

    const btnPay = document.getElementById('btn-pay-selected');
    const badge = document.getElementById('btn-pay-selected-badge');

    if (selectedCount > 0) {
        btnPay.disabled = false;
        btnPay.className = 'px-4 py-2 rounded-lg text-xs font-semibold shadow-xs transition-colors flex items-center gap-2 bg-[#1e3a5f] hover:bg-[#142944] text-white cursor-pointer';
        badge.classList.remove('hidden');
        badge.innerText = selectedCount;
    } else {
        btnPay.disabled = true;
        btnPay.className = 'px-4 py-2 rounded-lg text-xs font-semibold shadow-xs transition-colors flex items-center gap-2 bg-slate-100 text-slate-400 border border-slate-200 cursor-not-allowed';
        badge.classList.add('hidden');
    }
}

// ==================== MODAL XÁC NHẬN & MỞ VNPAY ====================

function openPaySingle(id) {
    const item = chargeState.tabs.UNPAID.items.find(x => x.id === id);
    if (item) openConfirmModal([item], false);
}

function openPaySelected() {
    const selectedItems = chargeState.tabs.UNPAID.items.filter(
        i => isUnpaidStatus(i.status) && chargeState.selectedIds.has(i.id)
    );
    if (selectedItems.length > 0) openConfirmModal(selectedItems, false);
}

function openPayAllLoadedUnpaid() {
    const unpaidItems = chargeState.tabs.UNPAID.items.filter(i => isUnpaidStatus(i.status));
    openConfirmModal(unpaidItems, true);
}

function openConfirmModal(items, payAllUnpaid = false) {
    const totalAmount = payAllUnpaid
        ? Number(chargeState.summary.totalUnpaid || 0)
        : items.reduce((sum, i) => sum + Number(i.amount || 0), 0);

    const count = payAllUnpaid
        ? Number(chargeState.summary.unpaidCount || items.length)
        : items.length;

    if (count <= 0 || totalAmount <= 0) {
        notify('Không có khoản phí hợp lệ để thanh toán.', 'warning');
        return;
    }

    chargeState.pendingPayAll = payAllUnpaid;
    chargeState.pendingPayChargeIds = payAllUnpaid ? [] : items.map(i => i.id);

    document.getElementById('modal-subtitle').innerText = count === 1 && items[0]
        ? `Khoản phạt: ${items[0].resourceTitle || items[0].chargeTypeName}`
        : `Thanh toán ${payAllUnpaid ? 'toàn bộ ' : ''}${count} khoản phí phạt`;

    document.getElementById('modal-pay-amount').innerText = `${totalAmount.toLocaleString('vi-VN')} ₫`;

    const multiBox = document.getElementById('modal-multi-items-box');
    const multiList = document.getElementById('modal-multi-list');

    if (items.length > 1 || (payAllUnpaid && count > 1 && items.length > 0)) {
        multiBox.classList.remove('hidden');
        document.getElementById('modal-multi-count').innerText = count;

        const rowsHtml = items.map(f => `
            <div class="flex items-center justify-between text-[11px] pt-1 first:pt-0">
                <span class="text-slate-700 truncate max-w-[220px]">• ${escapeHtml(f.resourceTitle || f.chargeTypeName || 'Khoản phí')}</span>
                <span class="font-bold text-slate-900 ml-2 whitespace-nowrap">${Number(f.amount || 0).toLocaleString('vi-VN')} ₫</span>
            </div>
        `).join('');

        const remainingCount = payAllUnpaid ? Math.max(0, count - items.length) : 0;
        const moreNote = remainingCount > 0
            ? `<div class="text-[11px] text-slate-400 italic pt-1">... và ${remainingCount} khoản phí chưa thanh toán khác</div>`
            : '';

        multiList.innerHTML = rowsHtml + moreNote;
    } else {
        multiBox.classList.add('hidden');
        multiList.innerHTML = '';
    }

    resetVnpayButton();

    const modal = document.getElementById('charge-confirm-modal');
    const box = document.getElementById('charge-confirm-modal-box');
    modal.classList.remove('hidden');
    modal.classList.add('flex');
    setTimeout(() => {
        box.classList.remove('scale-95', 'opacity-0');
        box.classList.add('scale-100', 'opacity-100');
    }, 10);
}

function closeConfirmModal(force = false) {
    if (chargeState.isCreatingPayment && !force) return;
    const modal = document.getElementById('charge-confirm-modal');
    const box = document.getElementById('charge-confirm-modal-box');
    if (!modal || !box) return;

    box.classList.remove('scale-100', 'opacity-100');
    box.classList.add('scale-95', 'opacity-0');
    setTimeout(() => {
        modal.classList.add('hidden');
        modal.classList.remove('flex');
    }, 150);
}

async function proceedVnpayPayment() {
    if (chargeState.isCreatingPayment) return;
    chargeState.isCreatingPayment = true;

    const btn = document.getElementById('btn-confirm-vnpay');
    if (btn) {
        btn.disabled = true;
        btn.innerHTML = '<i class="fa-solid fa-circle-notch fa-spin"></i><span>Đang kết nối VNPAY...</span>';
    }

    // Mở tab trống đồng bộ trong sự kiện click để không bị trình duyệt chặn popup
    const paymentTab = window.open('about:blank', '_blank');

    try {
        const endpoint = (typeof API !== 'undefined' && API?.private?.payment?.createVnpay)
            || '/api/payments/vnpay/create';

        const response = await apiClient.private.post(endpoint, {
            chargeIds: chargeState.pendingPayChargeIds,
            payAllUnpaid: chargeState.pendingPayAll
        });

        const data = await response.json().catch(() => ({}));
        if (!response.ok) {
            throw new Error(data.detail || data.message || 'Không thể tạo giao dịch thanh toán VNPAY.');
        }

        if (!data.paymentUrl || !data.transactionCode) {
            throw new Error('Không nhận được thông tin giao dịch hợp lệ từ máy chủ.');
        }

        const popupBlocked = !paymentTab || paymentTab.closed;
        if (!popupBlocked) {
            paymentTab.location.href = data.paymentUrl;
            chargePaymentWatch.paymentTab = paymentTab;
        } else {
            chargePaymentWatch.paymentTab = null;
        }

        closeConfirmModal(true);
        openChargePaymentWaitingModal(data.transactionCode, data.paymentUrl, data.expiredAt, data.totalAmount, popupBlocked);
        startWatchingChargePayment(data.transactionCode);
    } catch (err) {
        if (paymentTab && !paymentTab.closed) {
            paymentTab.close();
        }
        chargePaymentWatch.paymentTab = null;
        notify(err.message || 'Lỗi kết nối cổng thanh toán VNPAY.', 'error');
    } finally {
        resetVnpayButton();
    }
}

// ==================== MODAL CHỜ & KẾT QUẢ VNPAY (ĐỒNG BỘ CARD REGISTRATION) ====================

function openChargePaymentWaitingModal(transactionCode, paymentUrl, expiredAt, totalAmount, popupBlocked) {
    const modal = document.getElementById('payment-modal');
    if (!modal) return;

    chargePaymentWatch.activeTransactionCode = transactionCode;
    chargePaymentWatch.isCompleted = false;

    const reopenLink = document.getElementById('btn-reopen-vnpay');
    if (reopenLink) {
        reopenLink.href = paymentUrl;
        reopenLink.onclick = (ev) => {
            if (chargePaymentWatch.paymentTab && !chargePaymentWatch.paymentTab.closed) {
                ev.preventDefault();
                chargePaymentWatch.paymentTab.focus();
            }
        };
    }

    const txnEl = document.getElementById('payment-modal-txn-code');
    if (txnEl) txnEl.textContent = transactionCode;

    const amountText = formatCurrency(totalAmount);
    const message = popupBlocked
        ? `Trình duyệt vừa chặn mở tab tự động. Vui lòng nhấn nút "Mở lại trang thanh toán VNPAY" bên dưới để thanh toán số tiền ${amountText}.`
        : `Vui lòng hoàn tất thanh toán số tiền ${amountText} ở tab VNPAY vừa mở. Trang này sẽ tự động cập nhật ngay khi có kết quả.`;

    renderChargePaymentModalState({
        type: 'waiting',
        title: 'Đang chờ thanh toán VNPAY...',
        message
    });

    startChargePaymentCountdown(expiredAt, transactionCode);

    modal.classList.remove('hidden');
    modal.classList.add('flex');
}

function closeChargePaymentModal() {
    stopWatchingChargePayment();

    const modal = document.getElementById('payment-modal');
    if (modal) {
        modal.classList.add('hidden');
        modal.classList.remove('flex');
    }
}

function handlePaymentSuccessDone() {
    closeChargePaymentModal();
    if (chargeState.activeTab !== 'PAID') {
        switchTab('PAID', true);
    } else {
        loadCharges(true, 'PAID');
    }
}

function renderChargePaymentModalState({ type, title, message }) {
    const icons = {
        waiting: document.getElementById('payment-modal-icon-waiting'),
        success: document.getElementById('payment-modal-icon-success'),
        warning: document.getElementById('payment-modal-icon-warning'),
        error: document.getElementById('payment-modal-icon-error')
    };

    Object.entries(icons).forEach(([key, el]) => {
        if (!el) return;
        const isCurrent = key === type;
        el.classList.toggle('hidden', !isCurrent);
        el.classList.toggle('flex', isCurrent);
    });

    const titleEl = document.getElementById('payment-modal-title');
    const msgEl = document.getElementById('payment-modal-message');
    if (titleEl) titleEl.textContent = title;
    if (msgEl) msgEl.textContent = message;

    const countdownWrap = document.getElementById('payment-modal-countdown-wrap');
    if (countdownWrap) {
        countdownWrap.classList.toggle('hidden', type !== 'waiting');
        countdownWrap.classList.toggle('flex', type === 'waiting');
    }

    const actionsWaiting = document.getElementById('payment-modal-actions-waiting');
    const actionsSuccess = document.getElementById('payment-modal-actions-success');
    const actionsRetry = document.getElementById('payment-modal-actions-retry');

    if (actionsWaiting) {
        actionsWaiting.classList.toggle('hidden', type !== 'waiting');
        actionsWaiting.classList.toggle('flex', type === 'waiting');
    }
    if (actionsSuccess) {
        actionsSuccess.classList.toggle('hidden', type !== 'success');
        actionsSuccess.classList.toggle('flex', type === 'success');
    }
    if (actionsRetry) {
        const showRetry = type === 'warning' || type === 'error';
        actionsRetry.classList.toggle('hidden', !showRetry);
        actionsRetry.classList.toggle('flex', showRetry);
    }
}

function startChargePaymentCountdown(expiredAt, transactionCode) {
    if (chargePaymentWatch.countdownTimer) {
        clearInterval(chargePaymentWatch.countdownTimer);
        chargePaymentWatch.countdownTimer = null;
    }

    const countdownEl = document.getElementById('payment-modal-countdown');
    const expireMs = parseUtcMs(expiredAt);
    if (!countdownEl || Number.isNaN(expireMs)) return;

    const tick = () => {
        const remainingSec = Math.max(0, Math.floor((expireMs - Date.now()) / 1000));
        const mins = String(Math.floor(remainingSec / 60)).padStart(2, '0');
        const secs = String(remainingSec % 60).padStart(2, '0');
        countdownEl.textContent = `${mins}:${secs}`;

        if (remainingSec <= 0) {
            clearInterval(chargePaymentWatch.countdownTimer);
            chargePaymentWatch.countdownTimer = null;
            pollChargePaymentStatusOnce(transactionCode, true);
        }
    };

    tick();
    chargePaymentWatch.countdownTimer = setInterval(tick, 1000);
}

function startWatchingChargePayment(transactionCode) {
    if (chargePaymentWatch.pollTimer) {
        clearInterval(chargePaymentWatch.pollTimer);
        chargePaymentWatch.pollTimer = null;
    }
    if (chargePaymentWatch.channel) {
        chargePaymentWatch.channel.close();
        chargePaymentWatch.channel = null;
    }

    chargePaymentWatch.activeTransactionCode = transactionCode;

    if ('BroadcastChannel' in window) {
        chargePaymentWatch.channel = new BroadcastChannel('charge-payment');
        chargePaymentWatch.channel.onmessage = (event) => {
            const msg = event.data;
            if (msg && msg.transactionCode === transactionCode && msg.status) {
                handleChargePaymentTerminalState(msg.status, transactionCode);
            }
        };
    }

    chargePaymentWatch.pollTimer = setInterval(() => {
        pollChargePaymentStatusOnce(transactionCode, false);
    }, CHARGE_POLL_INTERVAL_MS);
}

async function pollChargePaymentStatusOnce(transactionCode, markExpiredIfStillPending = false) {
    if (chargePaymentWatch.isCompleted || chargePaymentWatch.activeTransactionCode !== transactionCode) return;

    try {
        const url = `/api/payments/${encodeURIComponent(transactionCode)}/status?_t=${Date.now()}`;
        const res = (typeof apiClient !== 'undefined' && apiClient?.private?.get)
            ? await apiClient.private.get(url)
            : await fetch(url, { method: 'GET', cache: 'no-store', headers: { Accept: 'application/json' } });

        if (res.status === 401 || res.status === 404) {
            stopWatchingChargePayment();
            return;
        }
        if (!res.ok) return;

        const data = await res.json().catch(() => ({}));
        if (data.isPaid) {
            handleChargePaymentTerminalState('PAID', transactionCode);
        } else if (data.isCancelled) {
            handleChargePaymentTerminalState('CANCELLED', transactionCode);
        } else if (data.isFailed) {
            handleChargePaymentTerminalState('FAILED', transactionCode);
        } else if (data.isExpired || markExpiredIfStillPending) {
            handleChargePaymentTerminalState('EXPIRED', transactionCode);
        }
    } catch (err) {
        console.warn('Kiểm tra trạng thái thanh toán phí phạt thất bại tạm thời:', err);
    }
}

function stopWatchingChargePayment() {
    if (chargePaymentWatch.pollTimer) {
        clearInterval(chargePaymentWatch.pollTimer);
        chargePaymentWatch.pollTimer = null;
    }
    if (chargePaymentWatch.countdownTimer) {
        clearInterval(chargePaymentWatch.countdownTimer);
        chargePaymentWatch.countdownTimer = null;
    }
    if (chargePaymentWatch.channel) {
        chargePaymentWatch.channel.close();
        chargePaymentWatch.channel = null;
    }
}

function handleChargePaymentTerminalState(status, transactionCode) {
    if (chargePaymentWatch.isCompleted) return;
    chargePaymentWatch.isCompleted = true;
    stopWatchingChargePayment();

    const normalized = String(status).toUpperCase();

    if (normalized === 'PAID' || normalized === 'SUCCESS') {
        renderChargePaymentModalState({
            type: 'success',
            title: 'Thanh toán thành công!',
            message: `Giao dịch ${transactionCode} đã được xác nhận. Các khoản phí liên quan đã được gạch nợ trên tài khoản của bạn.`
        });
        window.dispatchEvent(new CustomEvent('notifications:changed'));

        // Làm mới ngay dữ liệu ở nền để số liệu và danh sách cập nhật tức thì
        invalidateAllChargeTabs();
        loadCharges(true, chargeState.activeTab);
        return;
    }

    if (normalized === 'CANCELLED') {
        renderChargePaymentModalState({
            type: 'warning',
            title: 'Giao dịch đã bị hủy',
            message: 'Bạn đã hủy thanh toán trên cổng VNPAY. Các khoản phí vẫn giữ nguyên, bạn có thể đóng hộp thoại và thử thanh toán lại.'
        });
        return;
    }

    if (normalized === 'EXPIRED') {
        renderChargePaymentModalState({
            type: 'error',
            title: 'Giao dịch đã hết hạn',
            message: 'Mã thanh toán VNPAY đã quá thời gian hiệu lực. Vui lòng đóng hộp thoại và tạo giao dịch mới.'
        });
        return;
    }

    renderChargePaymentModalState({
        type: 'error',
        title: 'Thanh toán không thành công',
        message: 'Giao dịch chưa hoàn tất hoặc bị ngân hàng từ chối. Vui lòng kiểm tra lại và thử thanh toán lại.'
    });
}

function handleVnpayReturnNotice() {
    const url = new URL(window.location.href);
    const paymentStatus = url.searchParams.get('payment');
    const code = url.searchParams.get('code');
    if (!paymentStatus) return;

    if (paymentStatus === 'success') {
        notify(`Thanh toán thành công${code ? ` (Mã GD: ${code})` : ''}! Các khoản phí đã được gạch nợ.`, 'success');
        window.dispatchEvent(new CustomEvent('notifications:changed'));
    } else if (paymentStatus === 'cancelled') {
        notify('Bạn đã hủy giao dịch thanh toán trên cổng VNPAY.', 'warning');
    } else {
        notify('Thanh toán không thành công hoặc chữ ký không hợp lệ. Vui lòng thử lại.', 'error');
    }

    url.searchParams.delete('payment');
    url.searchParams.delete('code');
    window.history.replaceState(window.history.state, document.title, url.pathname + url.search);
}

// ==================== KHỞI TẠO ====================

document.addEventListener('DOMContentLoaded', () => {
    document.getElementById('btn-close-payment-waiting')?.addEventListener('click', closeChargePaymentModal);
    document.getElementById('btn-retry-payment')?.addEventListener('click', closeChargePaymentModal);
    document.getElementById('btn-payment-success-done')?.addEventListener('click', handlePaymentSuccessDone);

    window.addEventListener('beforeunload', () => {
        stopWatchingChargePayment();
    });

    handleVnpayReturnNotice();

    const sentinel = document.getElementById('infinite-scroll-sentinel');
    const observer = new IntersectionObserver((entries) => {
        const currentTabState = chargeState.tabs[chargeState.activeTab];
        if (entries[0].isIntersecting && currentTabState.initialized && currentTabState.hasMore && !currentTabState.isLoading) {
            loadCharges(false, chargeState.activeTab);
        }
    }, {
        rootMargin: '200px'
    });

    observer.observe(sentinel);

    const initialTab = getChargeTabFromUrl();
    if (initialTab !== chargeState.activeTab) {
        switchTab(initialTab, false);
    } else {
        loadCharges(true, chargeState.activeTab);
    }

    window.addEventListener('popstate', () => {
        switchTab(getChargeTabFromUrl(), false);
    });
});