const EMPTY_GUID = '00000000-0000-0000-0000-000000000000';
const VALID_BORROW_TABS = ['borrowed', 'history'];
const DEFAULT_BORROW_TAB = 'borrowed';

const ACTIVE_LOAN_STATUSES = new Set(['ACTIVE', 'DUE_SOON', 'OVERDUE']);
const PAST_LOAN_STATUSES = new Set(['RETURNED', 'LOST']);

const STATUS_META = {
    PENDING: { label: 'Chờ duyệt', cls: 'bg-amber-50 text-amber-700 border border-amber-200/60' },
    APPROVED: { label: 'Đã duyệt (Đang soạn sách)', cls: 'bg-blue-50 text-blue-700 border border-blue-200/60' },
    READY_FOR_PICKUP: { label: 'Sẵn sàng nhận tại quầy', cls: 'bg-sky-50 text-sky-700 border border-sky-200/60' },
    DELIVERING: { label: 'Đang giao hàng', cls: 'bg-indigo-50 text-indigo-700 border border-indigo-200/60' },
    ACTIVE: { label: 'Đang mượn', cls: 'bg-emerald-50 text-emerald-700 border border-emerald-200/60' },
    DUE_SOON: { label: 'Sắp đến hạn', cls: 'bg-orange-50 text-orange-700 border border-orange-200/60' },
    OVERDUE: { label: 'Quá hạn', cls: 'bg-red-50 text-red-700 border border-red-200/60' },
    COMPLETED: { label: 'Đã hoàn tất', cls: 'bg-teal-50 text-teal-700 border border-teal-200/60' },
    RETURNED: { label: 'Đã hoàn trả', cls: 'bg-slate-50 text-slate-600 border border-slate-200/60' },
    CANCELLED: { label: 'Đã hủy', cls: 'bg-slate-100/70 text-slate-500 border border-slate-200' },
    REJECTED: { label: 'Bị từ chối', cls: 'bg-rose-50 text-rose-700 border border-rose-200/60' },
    EXPIRED: { label: 'Đã hết hạn', cls: 'bg-fuchsia-50 text-fuchsia-700 border border-fuchsia-200/60' },
    LOST: { label: 'Làm mất / Đã đền', cls: 'bg-stone-100 text-red-800 border border-red-300 font-bold' }
};

let appState = {
    activeTab: DEFAULT_BORROW_TAB,
    borrowed: { items: [], page: 1, pageSize: 6, hasMore: true, totalItems: 0, loading: false },
    history: { items: [], page: 1, pageSize: 6, hasMore: true, totalItems: 0, loading: false }
};

let selectedCancelId = null;
let selectedRenewLoanItemId = null;
let isCancelling = false;
let isRenewing = false;

function escapeHtml(str) {
    return String(str ?? '')
        .replace(/&/g, '&')
        .replace(/</g, '<')
        .replace(/>/g, '>')
        .replace(/"/g, '"')
        .replace(/'/g, '&#39;');
}

function getItemKey(item) {
    if (item.loanItemId && item.loanItemId !== EMPTY_GUID) {
        return `loan:${item.loanItemId}`;
    }
    return `req:${item.borrowItemId}`;
}

function getNormalizedStatus(status) {
    return (status || '').trim().toUpperCase();
}

function isActiveLoanItem(item) {
    return ACTIVE_LOAN_STATUSES.has(getNormalizedStatus(item.borrowItemStatus));
}

function isPastLoanItem(item) {
    return PAST_LOAN_STATUSES.has(getNormalizedStatus(item.borrowItemStatus));
}

function getStatusLabel(status) {
    const key = getNormalizedStatus(status);
    return STATUS_META[key]?.label || status || 'Không rõ';
}

function getStatusBadge(status) {
    const key = getNormalizedStatus(status);
    const meta = STATUS_META[key] || {
        label: status || 'Không rõ',
        cls: 'bg-slate-50 text-slate-600 border border-slate-200/60'
    };
    return `<span class="${meta.cls} text-[10px] font-semibold px-2.5 py-0.5 rounded-full">${escapeHtml(meta.label)}</span>`;
}

function formatDaysLeftText(daysLeft) {
    if (daysLeft < 0) return `Quá hạn ${Math.abs(daysLeft)} ngày`;
    if (daysLeft === 0) return 'Hạn trả hôm nay';
    return `Còn ${daysLeft} ngày`;
}

function getDaysLeftColorClass(daysLeft) {
    if (daysLeft < 0) return 'text-rose-600';
    if (daysLeft <= 3) return 'text-amber-600';
    return 'text-emerald-600';
}

function formatToVietnamTime(dateString) {
    if (!dateString) return 'N/A';
    const date = new Date(dateString);
    if (Number.isNaN(date.getTime())) return 'N/A';

    return date.toLocaleString('vi-VN', {
        timeZone: 'Asia/Ho_Chi_Minh',
        day: '2-digit',
        month: '2-digit',
        year: 'numeric',
        hour: '2-digit',
        minute: '2-digit',
        hour12: false
    });
}

function getBorrowTabFromUrl() {
    const tab = (new URLSearchParams(window.location.search).get('tab') || '').toLowerCase();
    return VALID_BORROW_TABS.includes(tab) ? tab : DEFAULT_BORROW_TAB;
}

function setModalBtnLoading(btn, isLoading, loadingText) {
    if (!btn) return;
    if (isLoading) {
        if (!btn.dataset.originalHtml) btn.dataset.originalHtml = btn.innerHTML;
        btn.disabled = true;
        btn.classList.add('opacity-70', 'cursor-not-allowed');
        btn.innerHTML = `<i class="fa-solid fa-spinner fa-spin mr-1.5"></i>${escapeHtml(loadingText)}`;
    } else {
        btn.disabled = false;
        btn.classList.remove('opacity-70', 'cursor-not-allowed');
        if (btn.dataset.originalHtml) btn.innerHTML = btn.dataset.originalHtml;
    }
}

document.addEventListener('DOMContentLoaded', function () {
    const initialTab = getBorrowTabFromUrl();
    if (initialTab !== appState.activeTab) {
        switchMainTab(initialTab, false);
    }

    loadNextPage('borrowed', true);
    loadNextPage('history', true);

    window.addEventListener('scroll', handleWindowScroll);
    window.addEventListener('popstate', () => {
        switchMainTab(getBorrowTabFromUrl(), false);
    });

    const confirmBtn = document.getElementById('btn-confirm-cancel-action');
    if (confirmBtn) {
        confirmBtn.addEventListener('click', function () {
            if (selectedCancelId && !isCancelling) {
                cancelBorrowRequest(selectedCancelId);
            }
        });
    }

    const renewConfirmBtn = document.getElementById('btn-confirm-renew-action');
    if (renewConfirmBtn) {
        renewConfirmBtn.addEventListener('click', function () {
            if (selectedRenewLoanItemId && !isRenewing) {
                renewLoanItem();
            }
        });
    }
});

function switchMainTab(tabName, pushHistory = true) {
    if (!VALID_BORROW_TABS.includes(tabName) || appState.activeTab === tabName) return;

    appState.activeTab = tabName;
    document.querySelectorAll('.main-tab-content').forEach(el => el.classList.add('hidden'));
    document.querySelectorAll('[id^="main-tab-btn-"]').forEach(el => {
        el.classList.remove('border-[#1e3a5f]', 'text-[#1e3a5f]');
        el.classList.add('border-transparent', 'text-slate-500');
    });

    document.getElementById(`main-tab-content-${tabName}`)?.classList.remove('hidden');
    const activeBtn = document.getElementById(`main-tab-btn-${tabName}`);
    activeBtn?.classList.remove('border-transparent', 'text-slate-500');
    activeBtn?.classList.add('border-[#1e3a5f]', 'text-[#1e3a5f]');

    if (pushHistory) {
        const url = new URL(window.location.href);
        url.searchParams.set('tab', tabName);
        const nextUrl = url.pathname + url.search;
        if (nextUrl !== window.location.pathname + window.location.search) {
            window.history.pushState({ tab: tabName }, document.title, nextUrl);
        }
    }

    handleWindowScroll();
}

function handleWindowScroll() {
    const state = appState[appState.activeTab];
    if (!state.hasMore || state.loading) return;

    if ((window.innerHeight + window.scrollY) >= document.documentElement.scrollHeight - 150) {
        loadNextPage(appState.activeTab, false);
    }
}

async function fetchAllData() {
    window.removeEventListener('scroll', handleWindowScroll);
    try {
        await Promise.all([
            loadNextPage('borrowed', true),
            loadNextPage('history', true)
        ]);
    } finally {
        window.addEventListener('scroll', handleWindowScroll);
    }
}

async function loadNextPage(type, isReset = false) {
    const state = appState[type];
    if (isReset) {
        state.page = 1;
        state.items = [];
        state.hasMore = true;
        state.loading = false;
    }

    if (!state.hasMore || state.loading) return;

    state.loading = true;
    const loader = document.getElementById(`loading-${type}`);
    if (loader && !isReset) loader.classList.remove('hidden');

    const containerId = type === 'borrowed' ? 'container-borrowed-items' : 'container-history-items';
    const container = document.getElementById(containerId);
    const badge = document.getElementById(`badge-count-${type}`);

    if (isReset && container) {
        container.innerHTML = `
            <div class="bg-white rounded-2xl border border-slate-200 py-10 text-center text-slate-400 text-xs">
                <i class="fa-solid fa-spinner fa-spin mr-1.5 text-[#1e3a5f]"></i> Đang tải dữ liệu...
            </div>`;
    }

    try {
        const response = await apiClient.private.get(API.private.borrowRequest.getTransaction, {
            params: {
                type: type,
                page: state.page,
                pageSize: state.pageSize,
                _t: Date.now()
            }
        });

        if (!response.ok) {
            const errData = await response.json().catch(() => null);
            showToast(errData?.message || 'Không thể tải dữ liệu.');
            if (isReset && container) {
                container.innerHTML = `<p class="text-center text-rose-500 text-xs py-6">Không thể tải danh mục dữ liệu.</p>`;
            }
            return;
        }

        const result = await response.json();
        const fetchedItems = result.items || [];
        state.totalItems = result.totalItems || 0;

        state.items = state.items.concat(fetchedItems);
        if (badge) badge.innerText = state.totalItems;

        state.hasMore = state.items.length < state.totalItems && fetchedItems.length > 0;
        if (state.hasMore) {
            state.page += 1;
        }

        renderPagedView(type, fetchedItems, isReset);
    } catch (err) {
        console.error(`[Borrow] Lỗi tải tab ${type}:`, err);
        if (isReset && container) {
            container.innerHTML = `<p class="text-center text-rose-500 text-xs py-6">Lỗi tải danh mục dữ liệu.</p>`;
            if (badge) badge.innerText = '0';
        }
    } finally {
        state.loading = false;
        if (loader) loader.classList.add('hidden');
        if (state.hasMore && appState.activeTab === type) {
            setTimeout(handleWindowScroll, 100);
        }
    }
}

function renderPagedView(type, itemsToRender, isReset) {
    const containerId = type === 'borrowed' ? 'container-borrowed-items' : 'container-history-items';
    const container = document.getElementById(containerId);
    if (!container) return;

    if (isReset) container.innerHTML = '';

    if (appState[type].items.length === 0) {
        if (type === 'borrowed') {
            container.innerHTML = `
                <div class="bg-white rounded-2xl border border-slate-200 p-10 text-center max-w-md mx-auto shadow-xs my-6">
                    <div class="w-14 h-14 rounded-full bg-slate-100 flex items-center justify-center mx-auto text-slate-400 mb-4">
                        <i class="fa-solid fa-book-bookmark text-xl"></i>
                    </div>
                    <h3 class="text-base font-bold text-slate-800 mb-1">Không có tài liệu hay yêu cầu nào</h3>
                    <p class="text-xs text-slate-500 max-w-sm mx-auto leading-relaxed">
                        Bạn chưa mượn hoặc chưa có yêu cầu mượn/đặt trước nào đang xử lý.
                    </p>
                </div>`;
        } else {
            container.innerHTML = `
                <div class="bg-white rounded-2xl border border-slate-200 p-10 text-center max-w-md mx-auto shadow-xs my-6">
                    <div class="w-14 h-14 rounded-full bg-slate-100 flex items-center justify-center mx-auto text-slate-400 mb-4">
                        <i class="fa-solid fa-clock-rotate-left text-xl"></i>
                    </div>
                    <h3 class="text-base font-bold text-slate-800 mb-1">Chưa có lịch sử giao dịch</h3>
                    <p class="text-xs text-slate-500 max-w-sm mx-auto leading-relaxed">
                        Nơi này sẽ lưu lại các tài liệu bạn đã trả và các yêu cầu đã hủy, từ chối hoặc hết hạn.
                    </p>
                </div>`;
        }
        return;
    }

    let html = '';
    itemsToRender.forEach(item => {
        const statusUpper = getNormalizedStatus(item.borrowItemStatus);
        const statusBadge = getStatusBadge(statusUpper);
        const itemKey = getItemKey(item);
        const safeTitle = escapeHtml(item.bookTitle || 'Không rõ');
        const safeAuthor = escapeHtml(item.author || 'Chưa rõ tác giả');
        const safeCover = escapeHtml(item.coverUrl || '/images/default-cover.jpg');
        const safeCode = item.requestCode ? escapeHtml(item.requestCode) : '';
        const safeMethod = escapeHtml(item.method || 'N/A');

        let infoHtml = '';
        let actionButtons = '';

        if (isActiveLoanItem(item)) {
            // Nhánh 1: Sách đang mượn thực tế (ACTIVE / DUE_SOON / OVERDUE)
            const daysLeft = Number(item.daysLeft ?? 0);
            const renewCount = Number(item.renewCount ?? 0);
            const canRenewBtn = statusUpper !== 'OVERDUE' && daysLeft >= 0 && daysLeft <= 3;

            infoHtml = `
                <span>Ngày mượn: ${formatToVietnamTime(item.borrowDate)}</span>
                <span>Hạn trả: ${formatToVietnamTime(item.dueDate)}</span>
                <span class="font-semibold ${getDaysLeftColorClass(daysLeft)}">
                    ${formatDaysLeftText(daysLeft)}
                </span>
                <span>Gia hạn: ${renewCount} lần</span>`;

            if (canRenewBtn) {
                actionButtons += `
                    <button type="button" onclick="confirmRenewLoanItem('${escapeHtml(item.loanItemId)}')" ${renewCount >= 1 ? 'disabled' : ''}
                            class="px-3 py-1.5 rounded-lg border text-xs font-semibold flex items-center gap-1.5 transition-colors ${renewCount >= 1 ? 'border-slate-200 text-slate-400 bg-slate-50 cursor-not-allowed' : 'border-slate-300 text-slate-700 hover:bg-slate-50 cursor-pointer'}">
                        <i class="fa-solid fa-rotate-right"></i> ${renewCount >= 1 ? 'Đã gia hạn' : 'Gia hạn'}
                    </button>`;
            }
        } else if (isPastLoanItem(item)) {
            // Nhánh 2: Sách đã kết thúc mượn trong lịch sử (RETURNED / LOST)
            infoHtml = `
                <span>Ngày mượn: ${formatToVietnamTime(item.borrowDate)}</span>
                <span>Hạn trả: ${formatToVietnamTime(item.dueDate)}</span>
                ${item.returnedAt ? `<span>Ngày trả: ${formatToVietnamTime(item.returnedAt)}</span>` : ''}
                ${safeCode ? `<span class="font-mono bg-slate-100 px-1.5 py-0.5 rounded text-slate-700">Mã: ${safeCode}</span>` : ''}`;
        } else {
            // Nhánh 3: Yêu cầu chưa phát sinh LoanItem (PENDING / APPROVED / READY_FOR_PICKUP / DELIVERING / CANCELLED / REJECTED / EXPIRED)
            infoHtml = `
                <span>Yêu cầu lúc: ${formatToVietnamTime(item.requestDate)}</span>
                <span>Phương thức: ${safeMethod}</span>
                ${safeCode ? `<span class="font-mono bg-slate-100 px-1.5 py-0.5 rounded text-slate-700">Mã: ${safeCode}</span>` : ''}`;

            if (type === 'borrowed' && item.canCancel) {
                actionButtons += `
                    <button type="button" onclick="confirmCancelRequest('${escapeHtml(item.borrowItemId)}')"
                            class="px-3 py-1.5 rounded-lg border border-rose-200 text-rose-600 hover:bg-rose-50 text-xs font-semibold flex items-center gap-1.5 transition-colors cursor-pointer">
                        <i class="fa-regular fa-circle-xmark"></i> Hủy yêu cầu
                    </button>`;
            }
        }

        actionButtons += `
            <button type="button" onclick="openDetailModal('${escapeHtml(itemKey)}')"
                    class="px-3 py-1.5 rounded-lg border border-slate-300 text-slate-700 hover:bg-slate-50 text-xs font-semibold flex items-center gap-1.5 transition-colors cursor-pointer">
                <i class="fa-regular fa-eye"></i> Chi tiết
            </button>`;

        html += `
            <div class="bg-white rounded-xl border border-slate-200 p-4 sm:p-5 flex flex-col sm:flex-row sm:items-center justify-between gap-4 shadow-xs">
                <div class="flex items-start gap-4">
                    <img src="${safeCover}" alt="${safeTitle}" class="w-20 h-28 object-cover rounded-lg shadow-xs flex-shrink-0 bg-slate-100" />
                    <div class="space-y-1.5">
                        <div class="flex flex-wrap items-center gap-2">
                            <h3 class="text-sm font-bold text-slate-900">${safeTitle}</h3>
                            ${statusBadge}
                        </div>
                        <p class="text-xs text-slate-500 font-medium">${safeAuthor}</p>
                        <div class="flex flex-wrap items-center gap-4 text-xs text-slate-500 pt-1">
                            ${infoHtml}
                        </div>
                    </div>
                </div>
                <div class="flex items-center gap-2 self-end sm:self-center">
                    ${actionButtons}
                </div>
            </div>`;
    });

    if (isReset) {
        container.innerHTML = html;
    } else {
        container.insertAdjacentHTML('beforeend', html);
    }
}

function confirmCancelRequest(borrowItemId) {
    const item = appState.borrowed.items.find(x => String(x.borrowItemId) === String(borrowItemId));
    if (!item) return;

    selectedCancelId = borrowItemId;
    document.getElementById('modal-book-title').innerText =
        `Bạn có chắc chắn muốn hủy yêu cầu mượn "${item.bookTitle}" không?`;

    const modal = document.getElementById('cancel-confirm-modal');
    const box = document.getElementById('modal-content-box');
    modal.classList.remove('hidden');
    setTimeout(() => {
        box.classList.remove('scale-95', 'opacity-0');
        box.classList.add('scale-100', 'opacity-100');
    }, 10);
}

function closeCancelModal() {
    if (isCancelling) return;
    const modal = document.getElementById('cancel-confirm-modal');
    const box = document.getElementById('modal-content-box');
    box.classList.remove('scale-100', 'opacity-100');
    box.classList.add('scale-95', 'opacity-0');
    setTimeout(() => {
        modal.classList.add('hidden');
        selectedCancelId = null;
    }, 200);
}

async function cancelBorrowRequest(borrowItemId) {
    const confirmBtn = document.getElementById('btn-confirm-cancel-action');
    isCancelling = true;
    setModalBtnLoading(confirmBtn, true, 'Đang hủy...');

    try {
        const response = await apiClient.private.delete(
            API.private.borrowRequest.cancleTransaction(borrowItemId)
        );

        if (!response.ok) {
            const errData = await response.json().catch(() => null);
            showToast(errData?.message || 'Không thể hủy yêu cầu này.');
            return;
        }

        isCancelling = false;
        closeCancelModal();
        await fetchAllData();
        window.dispatchEvent(new CustomEvent('notifications:changed'));
        showToast('Đã hủy yêu cầu thành công.');
    } catch (err) {
        console.error('Lỗi khi hủy yêu cầu:', err);
        showToast('Đã xảy ra lỗi kết nối.');
    } finally {
        isCancelling = false;
        setModalBtnLoading(confirmBtn, false);
    }
}

function openDetailModal(itemKey) {
    const item = [...appState.borrowed.items, ...appState.history.items]
        .find(x => getItemKey(x) === itemKey);
    if (!item) return;

    const safeSetText = (id, text) => {
        const el = document.getElementById(id);
        if (el) el.innerText = text;
    };
    const safeSetHtml = (id, html) => {
        const el = document.getElementById(id);
        if (el) el.innerHTML = html;
    };
    const toggleBox = (id, show) => {
        const el = document.getElementById(id);
        if (el) el.style.display = show ? 'block' : 'none';
    };

    const activeLoan = isActiveLoanItem(item);
    const pastLoan = isPastLoanItem(item);
    const hasLoan = activeLoan || pastLoan;
    // const isDelivery = (item.method || '').trim().toLowerCase() === 'giao tận nơi';
    const isDelivery = false

    const coverEl = document.getElementById('det-cover');
    if (coverEl) coverEl.src = item.coverUrl || '/images/default-cover.jpg';

    safeSetText('det-title', item.bookTitle || 'Không rõ');
    safeSetText('det-author', item.author || 'Chưa rõ tác giả');
    safeSetHtml('det-status-badge', getStatusBadge(item.borrowItemStatus));

    const hasRequestCode = Boolean(item.requestCode && item.requestCode.trim());
    const hasRequestDate = Boolean(item.requestDate && item.requestDate.trim());
    const hasRequestStatus = Boolean(item.borrowRequestStatus && item.borrowRequestStatus.trim());

    toggleBox('box-request-code', hasRequestCode);
    if (hasRequestCode) safeSetText('det-request-code', item.requestCode);

    toggleBox('box-carrier-code', isDelivery);
    if (isDelivery) {
        const tracking = item.carrierTrackingCode?.trim();
        safeSetText('det-carrier-code', tracking || 'Chưa có mã vận đơn');
    }

    safeSetText('det-method', item.method || 'Nhận tại thư viện');

    toggleBox('box-req-status', hasRequestStatus);
    if (hasRequestStatus) {
        safeSetText('det-req-status', getStatusLabel(item.borrowRequestStatus));
    }

    toggleBox('box-request-date', hasRequestDate);
    if (hasRequestDate) safeSetText('det-request-date', formatToVietnamTime(item.requestDate));

    toggleBox('box-borrow-date-detail', hasLoan && Boolean(item.borrowDate));
    toggleBox('box-due-date-detail', hasLoan && Boolean(item.dueDate));
    if (hasLoan) {
        safeSetText('det-borrow-date', formatToVietnamTime(item.borrowDate));
        safeSetText('det-due-date', formatToVietnamTime(item.dueDate));
    }

    toggleBox('box-due-return-detail', pastLoan && Boolean(item.returnedAt));
    if (pastLoan && item.returnedAt) {
        safeSetText('det-return-date', formatToVietnamTime(item.returnedAt));
    }

    toggleBox('box-days-left-detail', activeLoan);
    toggleBox('box-renew-count-detail', activeLoan);
    if (activeLoan) {
        const daysLeft = Number(item.daysLeft ?? 0);
        const daysLeftEl = document.getElementById('det-days-left');
        if (daysLeftEl) {
            daysLeftEl.className = `font-semibold ${getDaysLeftColorClass(daysLeft)}`;
            daysLeftEl.innerText = daysLeft > 0 && daysLeft <= 3
                ? `${formatDaysLeftText(daysLeft)} (Sắp đến hạn)`
                : formatDaysLeftText(daysLeft);
        }
        safeSetText('det-renew-count', `${item.renewCount || 0} lần (Tối đa 1 lần)`);
    }

    const modal = document.getElementById('detail-info-modal');
    const box = document.getElementById('detail-modal-box');
    if (modal && box) {
        modal.classList.remove('hidden');
        setTimeout(() => {
            box.classList.remove('scale-95', 'opacity-0');
            box.classList.add('scale-100', 'opacity-100');
        }, 10);
    }
}

function closeDetailModal() {
    const modal = document.getElementById('detail-info-modal');
    const box = document.getElementById('detail-modal-box');
    if (modal && box) {
        box.classList.remove('scale-100', 'opacity-100');
        box.classList.add('scale-95', 'opacity-0');
        setTimeout(() => {
            modal.classList.add('hidden');
        }, 200);
    }
}

function confirmRenewLoanItem(loanItemId) {
    const item = appState.borrowed.items.find(x => String(x.loanItemId) === String(loanItemId));
    if (!item) return;

    selectedRenewLoanItemId = loanItemId;
    document.getElementById('modal-renew-book-title').innerText =
        `Bạn có chắc chắn muốn gia hạn thêm 7 ngày cho "${item.bookTitle}" không?`;

    const modal = document.getElementById('renew-confirm-modal');
    const box = document.getElementById('renew-modal-content-box');
    modal.classList.remove('hidden');
    setTimeout(() => {
        box.classList.remove('scale-95', 'opacity-0');
        box.classList.add('scale-100', 'opacity-100');
    }, 10);
}

function closeRenewModal() {
    if (isRenewing) return;
    const modal = document.getElementById('renew-confirm-modal');
    const box = document.getElementById('renew-modal-content-box');
    box.classList.remove('scale-100', 'opacity-100');
    box.classList.add('scale-95', 'opacity-0');
    setTimeout(() => {
        modal.classList.add('hidden');
        selectedRenewLoanItemId = null;
    }, 200);
}

async function renewLoanItem() {
    if (!selectedRenewLoanItemId) {
        showToast('Không tìm thấy thông tin mã mượn tài liệu.');
        return;
    }

    const renewBtn = document.getElementById('btn-confirm-renew-action');
    isRenewing = true;
    setModalBtnLoading(renewBtn, true, 'Đang gia hạn...');

    try {
        const response = await apiClient.private.post(
            API.private.loanRenewal.renew(selectedRenewLoanItemId)
        );

        if (response.ok) {
            isRenewing = false;
            closeRenewModal();
            closeDetailModal();
            await fetchAllData();
            window.dispatchEvent(new CustomEvent('notifications:changed'));
            showToast('Gia hạn thành công!');
        } else {
            const result = await response.json().catch(() => null);
            showToast(result?.message || 'Gia hạn thất bại.');
        }
    } catch (error) {
        console.error('Lỗi khi gia hạn:', error);
        showToast('Đã xảy ra lỗi kết nối đến máy chủ.');
    } finally {
        isRenewing = false;
        setModalBtnLoading(renewBtn, false);
    }
}