const regState = {
    mode: 'NEW', // 'NEW' | 'RESUBMIT'
    emailVerificationToken: null,
    verifiedEmail: null,
    cooldownTimer: null,
    uploads: {
        Avatar: { sessionId: null, uploading: false, hasExisting: false },
        IdentityFront: { sessionId: null, uploading: false, hasExisting: false },
        IdentityBack: { sessionId: null, uploading: false, hasExisting: false }
    },
    isSubmitting: false
};

const paymentWatch = {
    pollTimer: null,
    countdownTimer: null,
    channel: null,
    activeTransactionCode: null,
    isCompleted: false,
    paymentTab: null
};

const UPLOAD_UI_MAP = {
    Avatar: { preview: 'preview-avatar', placeholder: 'placeholder-avatar', status: 'status-avatar', maxMb: 2 },
    IdentityFront: { preview: 'preview-front', placeholder: 'placeholder-front', status: 'status-front', maxMb: 5 },
    IdentityBack: { preview: 'preview-back', placeholder: 'placeholder-back', status: 'status-back', maxMb: 5 }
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

function unlockForm() {
    const wrapper = document.getElementById('form-wrapper');
    if (wrapper) wrapper.classList.remove('opacity-60', 'pointer-events-none');
}

function applyDraftToForm(draft, statusLabel) {
    if (!draft) return;

    document.getElementById('reg-fullname').value = draft.fullName || '';
    document.getElementById('reg-cccd').value = draft.idDocumentNumber || '';
    document.getElementById('reg-phone').value = draft.phone || '';

    const restoreImage = (url, uiKey) => {
        if (!url) return;
        const ui = UPLOAD_UI_MAP[uiKey];
        const img = document.getElementById(ui.preview);
        img.src = url;
        img.classList.remove('hidden');
        document.getElementById(ui.placeholder).classList.add('hidden');
        const statusEl = document.getElementById(ui.status);
        statusEl.className = 'text-[10px] text-emerald-600 font-semibold';
        statusEl.innerText = statusLabel;
        regState.uploads[uiKey].hasExisting = true;
    };

    restoreImage(draft.avatarUrl, 'Avatar');
    restoreImage(draft.idFrontUrl, 'IdentityFront');
    restoreImage(draft.idBackUrl, 'IdentityBack');
}

function switchUiToResubmitMode(rejectionReason) {
    regState.mode = 'RESUBMIT';

    document.getElementById('page-title').innerText = 'Bổ sung hồ sơ đăng ký thẻ';
    document.getElementById('page-subtitle').innerText = 'Cập nhật lại thông tin hoặc hình ảnh theo yêu cầu của thủ thư để tiếp tục xét duyệt (không cần thanh toán lại).';
    document.getElementById('mode-badge')?.classList.remove('hidden');
    document.getElementById('fee-summary-box')?.classList.add('hidden');
    document.getElementById('librarian-feedback-box')?.classList.remove('hidden');
    document.getElementById('librarian-note').innerText = rejectionReason || 'Vui lòng kiểm tra và cập nhật lại thông tin hồ sơ.';
    document.getElementById('btn-submit-label').innerText = 'Gửi lại hồ sơ xét duyệt';
}

function startResendCooldown(seconds) {
    const btn = document.getElementById('btn-send-otp');
    if (!btn) return;

    let left = seconds;
    btn.disabled = true;
    btn.innerText = `Gửi lại (${left}s)`;

    if (regState.cooldownTimer) clearInterval(regState.cooldownTimer);
    regState.cooldownTimer = setInterval(() => {
        left -= 1;
        if (left <= 0) {
            clearInterval(regState.cooldownTimer);
            regState.cooldownTimer = null;
            if (!regState.emailVerificationToken) {
                btn.disabled = false;
                btn.innerText = 'Gửi lại mã';
            }
        } else {
            btn.innerText = `Gửi lại (${left}s)`;
        }
    }, 1000);
}

async function handleSendOtp() {
    const emailInput = document.getElementById('reg-email');
    const email = emailInput.value.trim();
    if (!email) {
        notify('Vui lòng nhập địa chỉ email.', 'warning');
        return;
    }

    const btn = document.getElementById('btn-send-otp');
    btn.disabled = true;
    btn.innerText = 'Đang gửi...';

    try {
        const res = await apiClient.public.post(API.public.cardRegistration.sendOtp, { email });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) throw new Error(data.detail || data.message || 'Không thể gửi mã xác nhận.');

        document.getElementById('otp-input-row').classList.remove('hidden');
        notify(data.message || 'Đã gửi mã xác nhận 6 chữ số tới email của bạn.', 'success');
        startResendCooldown(data.cooldownSeconds || 60);
    } catch (err) {
        notify(err.message || 'Không thể gửi mã xác nhận.', 'error');
        btn.disabled = false;
        btn.innerText = 'Gửi mã xác nhận';
    }
}

async function handleVerifyOtp() {
    const email = document.getElementById('reg-email').value.trim();
    const otpCode = document.getElementById('reg-otp').value.trim();

    if (!/^\d{6}$/.test(otpCode)) {
        notify('Vui lòng nhập đủ 6 chữ số mã xác nhận.', 'warning');
        return;
    }

    const btn = document.getElementById('btn-verify-otp');
    btn.disabled = true;
    btn.innerText = 'Đang kiểm tra...';

    try {
        const res = await apiClient.public.post(API.public.cardRegistration.verifyOtp, { email, otpCode });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) throw new Error(data.detail || data.message || 'Mã xác nhận không hợp lệ.');

        regState.emailVerificationToken = data.emailVerificationToken;
        regState.verifiedEmail = data.email;

        if (regState.cooldownTimer) {
            clearInterval(regState.cooldownTimer);
            regState.cooldownTimer = null;
        }

        document.getElementById('reg-email').disabled = true;
        document.getElementById('btn-send-otp').disabled = true;
        document.getElementById('btn-send-otp').innerText = 'Đã xác thực';
        document.getElementById('otp-input-row').classList.add('hidden');
        document.getElementById('otp-verified-badge').classList.remove('hidden');

        unlockForm();

        if (data.mode === 'RESUBMIT') {
            switchUiToResubmitMode(data.rejectionReason);
            applyDraftToForm(data.draft, 'Đang dùng ảnh hiện tại');
            notify('Hồ sơ của bạn cần bổ sung thông tin. Vui lòng chỉnh sửa theo yêu cầu của thủ thư và gửi lại.', 'warning');
        } else if (data.draft) {
            applyDraftToForm(data.draft, 'Đang dùng ảnh đã lưu');
            notify('Đã khôi phục thông tin hồ sơ chưa thanh toán trước đó. Bạn có thể kiểm tra lại và tiếp tục thanh toán.', 'success');
        } else {
            notify('Xác thực email thành công! Mời bạn điền thông tin và tải ảnh hồ sơ.', 'success');
        }
    } catch (err) {
        notify(err.message, 'error');
        btn.disabled = false;
        btn.innerText = 'Xác nhận mã';
    }
}

async function handleFileSelected(uploadType, inputEl) {
    const file = inputEl.files?.[0];
    if (!file) return;

    const ui = UPLOAD_UI_MAP[uploadType];
    if (file.size > ui.maxMb * 1024 * 1024) {
        notify(`Ảnh vượt quá dung lượng tối đa ${ui.maxMb}MB.`, 'warning');
        inputEl.value = '';
        return;
    }

    const statusEl = document.getElementById(ui.status);
    statusEl.className = 'text-[10px] text-[#1e3a5f] font-semibold';
    statusEl.innerText = 'Đang tải lên...';
    regState.uploads[uploadType].uploading = true;

    try {
        const sessionRes = await apiClient.public.post(API.public.cardRegistration.createUploadSession, {
            emailVerificationToken: regState.emailVerificationToken,
            uploadType
        });
        const sessionData = await sessionRes.json().catch(() => ({}));
        if (!sessionRes.ok) throw new Error(sessionData.detail || 'Không thể khởi tạo phiên tải ảnh.');

        const formData = new FormData();
        Object.entries(sessionData.fields || {}).forEach(([k, v]) => formData.append(k, v));
        formData.append('file', file);

        const uploadRes = await fetch(sessionData.uploadUrl, { method: 'POST', body: formData });
        if (!uploadRes.ok) throw new Error('Tải ảnh lên máy chủ lưu trữ thất bại.');

        regState.uploads[uploadType].sessionId = sessionData.uploadSessionId;

        const previewImg = document.getElementById(ui.preview);
        previewImg.src = URL.createObjectURL(file);
        previewImg.classList.remove('hidden');
        document.getElementById(ui.placeholder).classList.add('hidden');

        statusEl.className = 'text-[10px] text-emerald-600 font-semibold';
        statusEl.innerText = 'Đã tải lên thành công';
    } catch (err) {
        regState.uploads[uploadType].sessionId = null;
        statusEl.className = 'text-[10px] text-rose-600 font-semibold';
        statusEl.innerText = 'Tải lên thất bại';
        notify(err.message, 'error');
    } finally {
        regState.uploads[uploadType].uploading = false;
    }
}

async function handleFormSubmit(e) {
    e.preventDefault();
    if (regState.isSubmitting) return;

    const fullName = document.getElementById('reg-fullname').value.trim();
    const idDocumentNumber = document.getElementById('reg-cccd').value.trim();
    const phone = document.getElementById('reg-phone').value.trim();

    if (fullName.length < 2) {
        notify('Vui lòng nhập họ và tên hợp lệ.', 'warning');
        return;
    }
    if (!/^\d{12}$/.test(idDocumentNumber)) {
        notify('Số CCCD phải gồm đúng 12 chữ số.', 'warning');
        return;
    }
    if (!/^0\d{9}$/.test(phone)) {
        notify('Số điện thoại phải gồm 10 chữ số, bắt đầu bằng số 0.', 'warning');
        return;
    }

    if (regState.uploads.Avatar.uploading ||
        regState.uploads.IdentityFront.uploading ||
        regState.uploads.IdentityBack.uploading) {
        notify('Ảnh đang được tải lên, vui lòng đợi hoàn tất.', 'warning');
        return;
    }

    if (regState.mode === 'NEW') {
        const missingAvatar = !regState.uploads.Avatar.sessionId && !regState.uploads.Avatar.hasExisting;
        const missingFront = !regState.uploads.IdentityFront.sessionId && !regState.uploads.IdentityFront.hasExisting;
        const missingBack = !regState.uploads.IdentityBack.sessionId && !regState.uploads.IdentityBack.hasExisting;

        if (missingAvatar || missingFront || missingBack) {
            notify('Vui lòng tải đủ ảnh thẻ 3x4 và 2 mặt CCCD.', 'warning');
            return;
        }

        if (paymentWatch.paymentTab && !paymentWatch.paymentTab.closed && !paymentWatch.isCompleted) {
            paymentWatch.paymentTab.focus();
            const modal = document.getElementById('payment-modal');
            if (modal) {
                modal.classList.remove('hidden');
                modal.classList.add('flex');
            }
            return;
        }
    }

    const submitBtn = document.getElementById('btn-submit-registration');
    const originalBtnText = submitBtn ? submitBtn.innerHTML : '';

    regState.isSubmitting = true;
    if (submitBtn) {
        submitBtn.disabled = true;
        submitBtn.innerText = regState.mode === 'NEW' ? 'Đang tạo phiên thanh toán...' : 'Đang gửi lại hồ sơ...';
    }

    let paymentTab = null;
    if (regState.mode === 'NEW') {
        paymentTab = window.open('about:blank', '_blank');
    }

    try {
        if (regState.mode === 'NEW') {
            const payload = {
                emailVerificationToken: regState.emailVerificationToken,
                email: regState.verifiedEmail || document.getElementById('reg-email')?.value.trim(),
                fullName,
                phone,
                idDocumentNumber,
                avatarUploadSessionId: regState.uploads.Avatar.sessionId || null,
                idFrontUploadSessionId: regState.uploads.IdentityFront.sessionId || null,
                idBackUploadSessionId: regState.uploads.IdentityBack.sessionId || null
            };

            const res = await apiClient.public.post(API.public.cardRegistration.submit, payload);
            const data = await res.json().catch(() => ({}));
            if (!res.ok) throw new Error(data.detail || data.message || 'Không thể tạo yêu cầu thanh toán.');

            if (!data.paymentUrl || !data.transactionCode) {
                throw new Error('Máy chủ không trả về thông tin thanh toán hợp lệ.');
            }

            regState.uploads.Avatar.hasExisting = true;
            regState.uploads.IdentityFront.hasExisting = true;
            regState.uploads.IdentityBack.hasExisting = true;
            regState.uploads.Avatar.sessionId = null;
            regState.uploads.IdentityFront.sessionId = null;
            regState.uploads.IdentityBack.sessionId = null;

            const popupBlocked = !paymentTab || paymentTab.closed;
            if (!popupBlocked) {
                paymentTab.location.href = data.paymentUrl;
                paymentWatch.paymentTab = paymentTab;
            } else {
                paymentWatch.paymentTab = null;
            }

            openPaymentWaitingModal(data.transactionCode, data.paymentUrl, data.expiredAt, popupBlocked);
            startWatchingPayment(data.transactionCode);
        } else {
            const payload = {
                emailVerificationToken: regState.emailVerificationToken,
                fullName,
                phone,
                idDocumentNumber,
                avatarUploadSessionId: regState.uploads.Avatar.sessionId || null,
                idFrontUploadSessionId: regState.uploads.IdentityFront.sessionId || null,
                idBackUploadSessionId: regState.uploads.IdentityBack.sessionId || null
            };

            const res = await apiClient.public.post(API.public.cardRegistration.resubmit, payload);
            const data = await res.json().catch(() => ({}));
            if (!res.ok) throw new Error(data.detail || data.message || 'Không thể gửi lại hồ sơ.');

            notify('Bổ sung hồ sơ thành công! Hồ sơ của bạn đã được chuyển lại cho thủ thư xét duyệt.', 'success');
            lockRegistrationFormAfterPaid();
            setTimeout(() => {
                window.location.replace("/");
            }, 1000);

        }
    } catch (err) {
        if (paymentTab && !paymentTab.closed) {
            paymentTab.close();
        }
        paymentWatch.paymentTab = null;
        notify(err.message || 'Có lỗi xảy ra khi gửi hồ sơ.', 'error');
    } finally {
        regState.isSubmitting = false;
        if (submitBtn && !paymentWatch.isCompleted) {
            submitBtn.disabled = false;
            submitBtn.innerHTML = originalBtnText;
        }
    }
}

function handlePaymentReturnBanner() {
    const params = new URLSearchParams(window.location.search);
    const payment = params.get('payment');
    const code = params.get('code');
    if (!payment) return;

    const box = document.getElementById('payment-result-box');
    const icon = document.getElementById('payment-result-icon');
    const title = document.getElementById('payment-result-title');
    const desc = document.getElementById('payment-result-desc');

    if (box) box.classList.remove('hidden');
    if (payment === 'success') {
        box?.classList.add('bg-emerald-50', 'border-emerald-200', 'text-emerald-900');
        icon?.classList.add('bg-emerald-100', 'text-emerald-600');
        if (icon) icon.innerHTML = '<i class="fa-solid fa-circle-check text-lg"></i>';
        if (title) title.innerText = 'Thanh toán đăng ký thẻ thành công!';
        if (desc) desc.innerText = `Mã giao dịch ${code || ''}. Hồ sơ của bạn đã được chuyển tới thủ thư xét duyệt. Thông tin tài khoản và mật khẩu sẽ được gửi về email đã đăng ký sau khi duyệt.`;
        notify('Thanh toán thành công! Hồ sơ đã được gửi chờ duyệt.', 'success');
    } else if (payment === 'cancelled') {
        box?.classList.add('bg-amber-50', 'border-amber-200', 'text-amber-900');
        icon?.classList.add('bg-amber-100', 'text-amber-600');
        if (icon) icon.innerHTML = '<i class="fa-solid fa-circle-exclamation text-lg"></i>';
        if (title) title.innerText = 'Giao dịch đã bị hủy';
        if (desc) desc.innerText = 'Bạn đã hủy thanh toán trên cổng VNPAY. Bạn có thể hoàn tất lại đăng ký bất cứ lúc nào.';
        notify('Bạn đã hủy thanh toán trên cổng VNPAY.', 'warning');
    } else {
        box?.classList.add('bg-rose-50', 'border-rose-200', 'text-rose-900');
        icon?.classList.add('bg-rose-100', 'text-rose-600');
        if (icon) icon.innerHTML = '<i class="fa-solid fa-triangle-exclamation text-lg"></i>';
        if (title) title.innerText = 'Thanh toán không thành công';
        if (desc) desc.innerText = 'Giao dịch không hoàn tất hoặc chữ ký không hợp lệ. Vui lòng thử lại.';
        notify('Thanh toán không thành công.', 'error');
    }

    window.history.replaceState({}, document.title, window.location.pathname);
}

function openPaymentWaitingModal(transactionCode, paymentUrl, expiredAt, popupBlocked) {
    const modal = document.getElementById('payment-modal');
    if (!modal) return;

    paymentWatch.activeTransactionCode = transactionCode;
    paymentWatch.isCompleted = false;

    const reopenLink = document.getElementById('btn-reopen-vnpay');
    if (reopenLink) {
        reopenLink.href = paymentUrl;
        reopenLink.onclick = (ev) => {
            if (paymentWatch.paymentTab && !paymentWatch.paymentTab.closed) {
                ev.preventDefault();
                paymentWatch.paymentTab.focus();
            }
        };
    }

    const txnEl = document.getElementById('payment-modal-txn-code');
    if (txnEl) txnEl.textContent = transactionCode;

    const message = popupBlocked
        ? 'Trình duyệt vừa chặn mở tab tự động. Vui lòng nhấn nút "Mở lại trang thanh toán VNPAY" bên dưới để thanh toán lệ phí 100.000đ.'
        : 'Vui lòng hoàn tất thanh toán lệ phí 100.000đ ở tab VNPAY vừa mở. Trang này sẽ tự động cập nhật ngay khi có kết quả.';

    renderPaymentModalState({
        type: 'waiting',
        title: 'Đang chờ thanh toán VNPAY...',
        message
    });

    startPaymentCountdown(expiredAt, transactionCode);

    modal.classList.remove('hidden');
    modal.classList.add('flex');
}

function closePaymentModal() {
    stopWatchingPayment();

    const modal = document.getElementById('payment-modal');
    if (modal) {
        modal.classList.add('hidden');
        modal.classList.remove('flex');
    }
}

function renderPaymentModalState({ type, title, message }) {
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

function startPaymentCountdown(expiredAt, transactionCode) {
    if (paymentWatch.countdownTimer) {
        clearInterval(paymentWatch.countdownTimer);
        paymentWatch.countdownTimer = null;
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
            clearInterval(paymentWatch.countdownTimer);
            paymentWatch.countdownTimer = null;
            pollPaymentStatusOnce(transactionCode);
        }
    };

    tick();
    paymentWatch.countdownTimer = setInterval(tick, 1000);
}

function startWatchingPayment(transactionCode) {
    if (paymentWatch.pollTimer) {
        clearInterval(paymentWatch.pollTimer);
        paymentWatch.pollTimer = null;
    }
    if (paymentWatch.channel) {
        paymentWatch.channel.close();
        paymentWatch.channel = null;
    }

    paymentWatch.activeTransactionCode = transactionCode;

    if ('BroadcastChannel' in window) {
        paymentWatch.channel = new BroadcastChannel('card-reg-payment');
        paymentWatch.channel.onmessage = (event) => {
            const msg = event.data;
            if (msg && msg.transactionCode === transactionCode && msg.status) {
                handlePaymentTerminalState(msg.status, transactionCode);
            }
        };
    }

    paymentWatch.pollTimer = setInterval(() => {
        pollPaymentStatusOnce(transactionCode);
    }, 3000);
}

async function pollPaymentStatusOnce(transactionCode) {
    if (paymentWatch.isCompleted || paymentWatch.activeTransactionCode !== transactionCode) return;

    try {
        const url = `/api/card-registrations/payment-status/${encodeURIComponent(transactionCode)}?token=${encodeURIComponent(regState.emailVerificationToken)}`;
        const res = await apiClient.public.get(url);

        if (res.status === 401 || res.status === 404) {
            stopWatchingPayment();
            return;
        }
        if (!res.ok) return;

        const data = await res.json().catch(() => ({}));
        if (data.paymentStatus && data.paymentStatus !== 'PENDING') {
            handlePaymentTerminalState(data.paymentStatus, transactionCode);
        }
    } catch (err) {
        console.warn('Kiểm tra trạng thái thanh toán thất bại tạm thời:', err);
    }
}

function stopWatchingPayment() {
    if (paymentWatch.pollTimer) {
        clearInterval(paymentWatch.pollTimer);
        paymentWatch.pollTimer = null;
    }
    if (paymentWatch.countdownTimer) {
        clearInterval(paymentWatch.countdownTimer);
        paymentWatch.countdownTimer = null;
    }
    if (paymentWatch.channel) {
        paymentWatch.channel.close();
        paymentWatch.channel = null;
    }
}

function handlePaymentTerminalState(status, transactionCode) {
    if (paymentWatch.isCompleted) return;
    paymentWatch.isCompleted = true;
    stopWatchingPayment();

    const normalized = String(status).toUpperCase();

    if (normalized === 'PAID') {
        renderPaymentModalState({
            type: 'success',
            title: 'Thanh toán thành công!',
            message: `Giao dịch ${transactionCode} đã được xác nhận. Hồ sơ đăng ký thẻ của bạn đã được gửi tới thủ thư để xét duyệt.`
        });
        lockRegistrationFormAfterPaid();
        return;
    }

    if (normalized === 'CANCELLED') {
        renderPaymentModalState({
            type: 'warning',
            title: 'Giao dịch đã bị hủy',
            message: 'Bạn đã hủy thanh toán trên cổng VNPAY. Thông tin hồ sơ và ảnh đã tải vẫn được giữ nguyên, bạn có thể bấm thử lại ngay.'
        });
        return;
    }

    if (normalized === 'EXPIRED') {
        renderPaymentModalState({
            type: 'error',
            title: 'Giao dịch đã hết hạn',
            message: 'Mã thanh toán VNPAY đã quá thời gian hiệu lực. Vui lòng đóng hộp thoại và bấm thanh toán để tạo phiên mới.'
        });
        return;
    }

    renderPaymentModalState({
        type: 'error',
        title: 'Thanh toán không thành công',
        message: 'Giao dịch chưa hoàn tất hoặc bị ngân hàng từ chối. Vui lòng kiểm tra lại và thử thanh toán lại.'
    });
}

function lockRegistrationFormAfterPaid() {
    const form = document.getElementById('card-registration-form');
    if (!form) return;

    form.querySelectorAll('input, button, select, textarea').forEach((el) => {
        el.disabled = true;
    });
}

document.addEventListener('DOMContentLoaded', () => {
    document.getElementById('btn-close-payment-waiting')?.addEventListener('click', closePaymentModal);
    document.getElementById('btn-retry-payment')?.addEventListener('click', closePaymentModal);

    window.addEventListener('beforeunload', () => {
        stopWatchingPayment();
    });

    handlePaymentReturnBanner();
});