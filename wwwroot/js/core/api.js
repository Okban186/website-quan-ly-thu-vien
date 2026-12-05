const API = {
    public: {
        auth: {
            login: '/api/accounts/login'
        },
        resources: {
            search: '/api/resources/advance-search',
            copies: (id) => `/api/resources/${id}/copies`,
            suggestions: (id) => `/api/resources/${id}/suggestions`
        },

        authors: {
            search: '/api/authors/search'
        },

        publishers: {
            search: '/api/publishers/search'
        },

        categories: {
            search: '/api/categories/search'
        },

        documentTypes: {
            search: '/api/document-types/search'
        },

        cardRegistration: {
            sendOtp: '/api/card-registrations/send-otp',
            verifyOtp: '/api/card-registrations/verify-otp',
            createUploadSession: '/api/card-registrations/upload-sessions',
            submit: '/api/card-registrations/submit',
            resubmit: '/api/card-registrations/resubmit'
        },

        notifications: {
            publicList: '/api/notifications/public'
        },
    },

    private: {
        auth: {
            logout: '/api/accounts/logout',
            changePassword: '/api/accounts/change-password',
            updateContact: '/api/accounts/contact',
            reportLost: '/api/accounts/report-lost'
        },

        borrowCart: {
            getqueue: '/api/borrow-carts/queue',
            bulkDelete: '/api/borrow-carts/queue/bulk-delete',
            add: (resourceId) => `/api/borrow-carts/queue/${resourceId}`
        },

        borrowRequest: {
            create: '/api/borrow-requests',
            getTransaction: '/api/borrow-requests/transactions',
            cancleTransaction: (id) => `/api/borrow-requests/cancel-request-item/${id}`
        },

        loanRenewal: {
            renew: (id) => `/api/loan-renewals/renew/${id}`
        },

        charge: {
            mine: '/api/charges/mine'
        },
        payment: {
            createVnpay: '/api/payments/vnpay/create'
        },
        notifications: {
            mine: '/api/notifications/me',
            unreadCount: '/api/notifications/unread-count',
            markRead: (id) => `/api/notifications/${id}/read`,
            markAllRead: '/api/notifications/read-all',
            broadcast: '/api/notifications/broadcast'
        },
    },

    system: {
        auth: {
            refresh: '/api/accounts/refresh'
        }
    }
};