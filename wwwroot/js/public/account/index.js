const VALID_ACCOUNT_TABS = ['info', 'card', 'security'];
const DEFAULT_ACCOUNT_TAB = 'info';
const RENEWAL_POLL_INTERVAL_MS = 15000; // Đổi thành 60000 nếu muốn 60 giây

let activeAccountTab = DEFAULT_ACCOUNT_TAB;
let isCreatingRenewal = false;

const renewalWatch = {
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

function parseUtcMs(value) {
    if (!value) return NaN;
    if (typeof value === 'string' && !/(Z|[+-]\d{2}:\d{2})$/i.test(value)) {
        return new Date(`${value}Z`).getTime();
    }
    return new Date(value).getTime();
}

function getAccountTabFromUrl() {
    const tab = (new URLSearchParams(window.location.search).get('tab') || '').toLowerCase();
    return VALID_ACCOUNT_TABS.includes(tab) ? tab : DEFAULT_ACCOUNT_TAB;
}

function switchTab(tabName, pushHistory = true) {
    if (!VALID_ACCOUNT_TABS.includes(tabName) || activeAccountTab === tabName) return;

    const targetContent = document.getElementById(`tab-content-${tabName}`);
    const activeBtn = document.getElementById(`tab-btn-${tabName}`);
    if (!targetContent || !activeBtn) return;

    activeAccountTab = tabName;

    document.querySelectorAll('.tab-content').forEach(el => el.classList.add('hidden'));
    document.querySelectorAll('.tab-btn').forEach(el => {
        el.classList.remove('border-[#1e3a5f]', 'text-[#1e3a5f]');
        el.classList.add('border-transparent', 'text-slate-500');
    });

    targetContent.classList.remove('hidden');
    activeBtn.classList.remove('border-transparent', 'text-slate-500');
    activeBtn.classList.add('border-[#1e3a5f]', 'text-[#1e3a5f]');

    if (pushHistory) {
        const url = new URL(window.location.href);
        url.searchParams.set('tab', tabName);
        const nextUrl = url.pathname + url.search;
        if (nextUrl !== window.location.pathname + window.location.search) {
            window.history.pushState({ tab: tabName }, document.title, nextUrl);
        }
    }
}

function handleVnpayCardRenewalReturnNotice() {
    const url = new URL(window.location.href);
    const paymentStatus = url.searchParams.get('payment');
    const code = url.searchParams.get('code');
    if (!paymentStatus) return;

    if (paymentStatus === 'success') {
        notify(`Gia hạn thẻ thành công${code ? ` (Mã GD: ${code})` : ''}! Thời hạn thẻ đã được cập nhật.`, 'success');
        window.dispatchEvent(new CustomEvent('notifications:changed'));
    } else if (paymentStatus === 'cancelled') {
        notify('Bạn đã hủy giao dịch gia hạn thẻ trên cổng VNPAY.', 'warning');
    } else {
        notify('Thanh toán gia hạn thẻ không thành công hoặc chữ ký không hợp lệ. Vui lòng thử lại.', 'error');
    }

    url.searchParams.delete('payment');
    url.searchParams.delete('code');
    window.history.replaceState(window.history.state, document.title, url.pathname + url.search);
}

document.addEventListener('DOMContentLoaded', () => {
    document.getElementById('btn-close-payment-waiting')?.addEventListener('click', closeRenewalPaymentModal);
    document.getElementById('btn-retry-payment')?.addEventListener('click', closeRenewalPaymentModal);

    window.addEventListener('beforeunload', () => {
        stopWatchingRenewalPayment();
    });

    handleVnpayCardRenewalReturnNotice();

    const initialTab = getAccountTabFromUrl();
    if (initialTab !== activeAccountTab) {
        switchTab(initialTab, false);
    }

    window.addEventListener('popstate', () => {
        switchTab(getAccountTabFromUrl(), false);
    });
});

// ==================== THÔNG TIN CÁ NHÂN ====================

function toggleEditMode(isEditing) {
    if (isEditing) {
        document.getElementById('profile-view-mode').classList.add('hidden');
        document.getElementById('profile-edit-form').classList.remove('hidden');
    } else {
        document.getElementById('profile-edit-form').classList.add('hidden');
        document.getElementById('profile-view-mode').classList.remove('hidden');
    }
}

async function submitUpdateContact(e) {
    e.preventDefault();
    const phone = document.getElementById('input-phone').value.trim();
    const email = document.getElementById('input-email').value.trim();
    const address = document.getElementById('input-address').value.trim();

    if (!phone) {
        notify("Số điện thoại không được để trống.");
        return;
    }

    const phoneRegex = /^0\d{9}$/;
    if (!phoneRegex.test(phone)) {
        notify("Số điện thoại không hợp lệ! Phải có đúng 10 chữ số và bắt đầu bằng số 0.");
        return;
    }

    if (!email) {
        notify("Email không được để trống.");
        return;
    }

    const emailRegex = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;
    if (!emailRegex.test(email)) {
        notify("Định dạng email không hợp lệ.");
        return;
    }

    if (!address) {
        notify("Địa chỉ không được để trống.");
        return;
    }

    const updatedData = { phone, email, address };

    try {
        const response = await apiClient.private.put(API.private.auth.updateContact, updatedData);

        if (response.ok) {
            document.getElementById('lbl-phone').innerText = updatedData.phone;
            document.getElementById('lbl-email').innerText = updatedData.email;
            document.getElementById('lbl-address').innerText = updatedData.address;

            toggleEditMode(false);

            const alertBox = document.getElementById('info-success-alert');
            if (alertBox) {
                alertBox.classList.remove('hidden');
                alertBox.classList.add('flex');
                setTimeout(() => {
                    alertBox.classList.add('hidden');
                    alertBox.classList.remove('flex');
                }, 2500);
            }
        } else {
            const errData = await response.json().catch(() => null);
            notify(errData?.detail || errData?.message || "Không thể cập nhật thông tin.");
        }
    } catch (err) {
        notify(err?.response?.data?.message || err?.message || "Có lỗi xảy ra khi cập nhật thông tin.");
    }
}

// ==================== GIA HẠN THẺ QUA VNPAY ====================

function openRenewalModal() {
    if (renewalWatch.paymentTab && !renewalWatch.paymentTab.closed && !renewalWatch.isCompleted) {
        renewalWatch.paymentTab.focus();
        const payModal = document.getElementById('payment-modal');
        if (payModal) {
            payModal.classList.remove('hidden');
            payModal.classList.add('flex');
        }
        return;
    }

    const modal = document.getElementById('renewal-select-modal');
    if (modal) {
        modal.classList.remove('hidden');
        modal.classList.add('flex');
    }
}

function closeRenewalSelectModal() {
    const modal = document.getElementById('renewal-select-modal');
    if (modal) {
        modal.classList.add('hidden');
        modal.classList.remove('flex');
    }
}

function handleInPersonRenewal() {
    closeRenewalSelectModal();
    const noticeBox = document.getElementById('in-person-notice-box');
    if (noticeBox) {
        noticeBox.classList.remove('hidden');
        noticeBox.classList.add('flex');
    }
}

function closeInPersonNotice() {
    const noticeBox = document.getElementById('in-person-notice-box');
    if (noticeBox) {
        noticeBox.classList.add('hidden');
        noticeBox.classList.remove('flex');
    }
}

async function proceedCardRenewalVnpay() {
    if (isCreatingRenewal) return;
    isCreatingRenewal = true;

    const btn = document.getElementById('btn-start-renewal-vnpay');
    const originalHtml = btn ? btn.innerHTML : '';
    if (btn) btn.disabled = true;

    const paymentTab = window.open('about:blank', '_blank');

    try {
        const endpoint = (typeof API !== 'undefined' && API?.private?.payment?.cardRenewalVnpay)
            || '/api/payments/vnpay/card-renewal';

        const response = await apiClient.private.post(endpoint, {});
        const data = await response.json().catch(() => ({}));

        if (!response.ok) {
            throw new Error(data.detail || data.message || 'Không thể tạo giao dịch gia hạn thẻ qua VNPAY.');
        }

        if (!data.paymentUrl || !data.transactionCode) {
            throw new Error('Không nhận được thông tin giao dịch hợp lệ từ máy chủ.');
        }

        const popupBlocked = !paymentTab || paymentTab.closed;
        if (!popupBlocked) {
            paymentTab.location.href = data.paymentUrl;
            renewalWatch.paymentTab = paymentTab;
        } else {
            renewalWatch.paymentTab = null;
        }

        closeRenewalSelectModal();
        openRenewalPaymentModal(data.transactionCode, data.paymentUrl, data.expiredAt, data.totalAmount, popupBlocked);
        startWatchingRenewalPayment(data.transactionCode);
    } catch (err) {
        if (paymentTab && !paymentTab.closed) {
            paymentTab.close();
        }
        renewalWatch.paymentTab = null;
        notify(err.message || 'Lỗi kết nối cổng thanh toán VNPAY.', 'error');
    } finally {
        isCreatingRenewal = false;
        if (btn && !renewalWatch.isCompleted) {
            btn.disabled = false;
            btn.innerHTML = originalHtml;
        }
    }
}

function openRenewalPaymentModal(transactionCode, paymentUrl, expiredAt, totalAmount, popupBlocked) {
    const modal = document.getElementById('payment-modal');
    if (!modal) return;

    renewalWatch.activeTransactionCode = transactionCode;
    renewalWatch.isCompleted = false;

    const reopenLink = document.getElementById('btn-reopen-vnpay');
    if (reopenLink) {
        reopenLink.href = paymentUrl;
        reopenLink.onclick = (ev) => {
            if (renewalWatch.paymentTab && !renewalWatch.paymentTab.closed) {
                ev.preventDefault();
                renewalWatch.paymentTab.focus();
            }
        };
    }

    const txnEl = document.getElementById('payment-modal-txn-code');
    if (txnEl) txnEl.textContent = transactionCode;

    const amountText = `${Number(totalAmount || 50000).toLocaleString('vi-VN')}đ`;
    const message = popupBlocked
        ? `Trình duyệt vừa chặn mở tab tự động. Vui lòng nhấn nút "Mở lại trang thanh toán VNPAY" bên dưới để thanh toán phí gia hạn ${amountText}.`
        : `Vui lòng hoàn tất thanh toán phí gia hạn ${amountText} ở tab VNPAY vừa mở. Trang này sẽ tự động cập nhật ngay khi có kết quả.`;

    renderRenewalPaymentModalState({
        type: 'waiting',
        title: 'Đang chờ thanh toán VNPAY...',
        message
    });

    startRenewalCountdown(expiredAt, transactionCode);

    modal.classList.remove('hidden');
    modal.classList.add('flex');
}

function closeRenewalPaymentModal() {
    stopWatchingRenewalPayment();

    const modal = document.getElementById('payment-modal');
    if (modal) {
        modal.classList.add('hidden');
        modal.classList.remove('flex');
    }
}

function renderRenewalPaymentModalState({ type, title, message }) {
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

function startRenewalCountdown(expiredAt, transactionCode) {
    if (renewalWatch.countdownTimer) {
        clearInterval(renewalWatch.countdownTimer);
        renewalWatch.countdownTimer = null;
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
            clearInterval(renewalWatch.countdownTimer);
            renewalWatch.countdownTimer = null;
            pollRenewalStatusOnce(transactionCode, true);
        }
    };

    tick();
    renewalWatch.countdownTimer = setInterval(tick, 1000);
}

function startWatchingRenewalPayment(transactionCode) {
    if (renewalWatch.pollTimer) {
        clearInterval(renewalWatch.pollTimer);
        renewalWatch.pollTimer = null;
    }
    if (renewalWatch.channel) {
        renewalWatch.channel.close();
        renewalWatch.channel = null;
    }

    renewalWatch.activeTransactionCode = transactionCode;

    if ('BroadcastChannel' in window) {
        renewalWatch.channel = new BroadcastChannel('card-renewal-payment');
        renewalWatch.channel.onmessage = (event) => {
            const msg = event.data;
            if (msg && msg.transactionCode === transactionCode && msg.status) {
                handleRenewalTerminalState(msg.status, transactionCode);
            }
        };
    }

    renewalWatch.pollTimer = setInterval(() => {
        pollRenewalStatusOnce(transactionCode, false);
    }, RENEWAL_POLL_INTERVAL_MS);
}

async function pollRenewalStatusOnce(transactionCode, markExpiredIfStillPending = false) {
    if (renewalWatch.isCompleted || renewalWatch.activeTransactionCode !== transactionCode) return;

    try {
        const url = `/api/payments/${encodeURIComponent(transactionCode)}/status?_t=${Date.now()}`;
        const res = (typeof apiClient !== 'undefined' && apiClient?.private?.get)
            ? await apiClient.private.get(url)
            : await fetch(url, { method: 'GET', cache: 'no-store', headers: { Accept: 'application/json' } });

        if (res.status === 401 || res.status === 404) {
            stopWatchingRenewalPayment();
            return;
        }
        if (!res.ok) return;

        const data = await res.json().catch(() => ({}));
        if (data.isPaid) {
            handleRenewalTerminalState('PAID', transactionCode);
        } else if (data.isCancelled) {
            handleRenewalTerminalState('CANCELLED', transactionCode);
        } else if (data.isFailed) {
            handleRenewalTerminalState('FAILED', transactionCode);
        } else if (data.isExpired || markExpiredIfStillPending) {
            handleRenewalTerminalState('EXPIRED', transactionCode);
        }
    } catch (err) {
        console.warn('Kiểm tra trạng thái gia hạn thẻ thất bại tạm thời:', err);
    }
}

function stopWatchingRenewalPayment() {
    if (renewalWatch.pollTimer) {
        clearInterval(renewalWatch.pollTimer);
        renewalWatch.pollTimer = null;
    }
    if (renewalWatch.countdownTimer) {
        clearInterval(renewalWatch.countdownTimer);
        renewalWatch.countdownTimer = null;
    }
    if (renewalWatch.channel) {
        renewalWatch.channel.close();
        renewalWatch.channel = null;
    }
}

function handleRenewalTerminalState(status, transactionCode) {
    if (renewalWatch.isCompleted) return;
    renewalWatch.isCompleted = true;
    stopWatchingRenewalPayment();

    const normalized = String(status).toUpperCase();

    if (normalized === 'PAID' || normalized === 'SUCCESS') {
        renderRenewalPaymentModalState({
            type: 'success',
            title: 'Gia hạn thẻ thành công!',
            message: `Giao dịch ${transactionCode} đã được xác nhận. Thẻ thư viện của bạn đã được tự động gia hạn thêm 12 tháng.`
        });
        window.dispatchEvent(new CustomEvent('notifications:changed'));
        return;
    }

    if (normalized === 'CANCELLED') {
        renderRenewalPaymentModalState({
            type: 'warning',
            title: 'Giao dịch đã bị hủy',
            message: 'Bạn đã hủy thanh toán trên cổng VNPAY. Bạn có thể đóng hộp thoại và thử thanh toán lại bất cứ lúc nào.'
        });
        return;
    }

    if (normalized === 'EXPIRED') {
        renderRenewalPaymentModalState({
            type: 'error',
            title: 'Giao dịch đã hết hạn',
            message: 'Mã thanh toán VNPAY đã quá thời gian hiệu lực. Vui lòng đóng hộp thoại và bấm thanh toán để tạo phiên mới.'
        });
        return;
    }

    renderRenewalPaymentModalState({
        type: 'error',
        title: 'Thanh toán không thành công',
        message: 'Giao dịch chưa hoàn tất hoặc bị ngân hàng từ chối. Vui lòng kiểm tra lại và thử thanh toán lại.'
    });
}

// ==================== ĐỔI MẬT KHẨU ====================

async function submitUpdatePassword(event) {
    event.preventDefault();

    const currentPassword = document.getElementById('sec-current-pw').value;
    const newPassword = document.getElementById('sec-new-pw').value;
    const confirmPassword = document.getElementById('sec-confirm-pw').value;

    const successAlert = document.getElementById('security-success-alert');
    const passwordRegex = /^(?=.*[A-Z])(?=.*\d)(?=.*[@$!%*?&._-]).{8,}$/;

    if (!currentPassword) {
        notify("Vui lòng nhập mật khẩu hiện tại.");
        return;
    }

    if (!passwordRegex.test(newPassword)) {
        notify("Mật khẩu mới không đạt chuẩn bảo mật!\n- Phải có tối thiểu 8 ký tự.\n- Phải chứa ít nhất 1 chữ hoa, 1 chữ số và 1 ký tự đặc biệt (@$!%*?&._-).");
        return;
    }

    if (newPassword !== confirmPassword) {
        notify("Mật khẩu mới và xác nhận mật khẩu không khớp!");
        return;
    }

    try {
        const response = await apiClient.private.post(API.private.auth.changePassword, {
            CurrentPassword: currentPassword,
            NewPassword: newPassword,
            ConfirmPassword: confirmPassword
        });

        if (response.ok) {
            if (successAlert) {
                successAlert.classList.remove('hidden');
                successAlert.classList.add('flex');
                setTimeout(() => {
                    successAlert.classList.add('hidden');
                    successAlert.classList.remove('flex');
                }, 3000);
            }
            event.target.reset();
        } else {
            const errData = await response.json().catch(() => null);
            notify(errData?.detail || errData?.message || "Không thể đổi mật khẩu, vui lòng kiểm tra lại thông tin.");
        }
    } catch (error) {
        notify(error?.message || "Đã xảy ra lỗi kết nối đến máy chủ.");
    }
}

function togglePasswordVisibility(inputId, iconId) {
    const input = document.getElementById(inputId);
    const icon = document.getElementById(iconId);

    if (input.type === 'password') {
        input.type = 'text';
        icon.classList.remove('fa-eye');
        icon.classList.add('fa-eye-slash');
    } else {
        input.type = 'password';
        icon.classList.remove('fa-eye-slash');
        icon.classList.add('fa-eye');
    }
}

// ==================== BÁO MẤT THẺ ====================

function openLostCardModal() {
    const modal = document.getElementById('lost-card-modal');
    if (modal) {
        modal.classList.remove('hidden');
        modal.classList.add('flex');
    }
}

function closeLostCardModal() {
    const modal = document.getElementById('lost-card-modal');
    if (modal) {
        modal.classList.add('hidden');
        modal.classList.remove('flex');
    }
}

async function executeReportLost() {
    closeLostCardModal();

    try {
        const response = await apiClient.private.post(API.private.auth.reportLost);

        if (response.ok) {
            notify("Đã khóa thẻ thành công! Vui lòng liên hệ thủ thư nếu tìm lại được thẻ.", 'success');
            setTimeout(() => location.reload(), 1500);
        } else {
            const errData = await response.json().catch(() => null);
            notify(errData?.detail || errData?.message || "Không thể thực hiện yêu cầu báo mất thẻ.");
        }
    } catch (err) {
        notify(err?.response?.data?.message || err?.message || "Có lỗi xảy ra khi báo mất thẻ.");
    }
}