/*global
    piranha userlist
*/

piranha.useredit= new Vue({
    el: "#useredit",
    data: {
        loading: true,
        isNew: false,
        userModel: null,
        currentUserName: null,
        totpStatus: null,
        totpEnrollment: null,
        totpConfirmCode: "",
        totpBusy: false
    },
    computed: {
        // Your own passkeys and authenticator app are managed on the
        // Account > Security page, so this only links there. For another
        // user the authenticator card on this page is shown instead.
        isEditingSelf: function () {
            return !this.isNew && this.userModel &&
                this.currentUserName === this.userModel.user.userName;
        }
    },
    methods: {
        bind: function (result) {
            this.userModel = result;
            this.isNew = result.user.id === "00000000-0000-0000-0000-000000000000";
            if (!this.isNew) {
                this.loadTotpStatus();
            }
        },
        load: function (id, isNew) {
            var self = this;

            var url = isNew ? piranha.baseUrl + "manager/user/add" : piranha.baseUrl + "manager/user/edit/" + id;

            fetch(url)
                .then(function (response) { return response.json(); })
                .then(function (result) {
                    self.bind(result);
                    self.loading = false;
                })
                .catch(function (error) { console.log("error:", error); });
        },
        getRoleRows: function () {
            var roleRows = Array();
            for (var i = 0, j = this.userModel.roles.length; i < j; i += 3) {
                roleRows.push(this.userModel.roles.slice(i, i + 3));
            }
            return roleRows;
        },
        save: function () {
            // Validate form
            var form = document.getElementById("usereditForm");
            if (form.checkValidity() === false) {
                form.classList.add("was-validated");
                return;
            }

            var ok = false;
            var self = this;
            console.log(JSON.stringify(self.userModel));
            fetch(piranha.baseUrl + "manager/user/save", {
                method: "post",
                headers: piranha.utils.antiForgeryHeaders(),
                body: JSON.stringify(self.userModel)
            })
            .then(function (response) {
                ok = response.ok;
                return response.json();
            })
            .then(function (result) {
                if (ok) {
                    self.bind(result);

                    piranha.notifications.push({
                        body: piranha.resources.texts.userIsSaved,
                        type: "success",
                        hide: true
                    });
                }
                else if (result.status) {
                    piranha.notifications.push(result.status);
                }
                else {
                    piranha.notifications.push({
                        body: "<strong>" + piranha.resources.texts.errorOccurred + "</strong>",
                        type: "danger",
                        hide: true
                    });
                }

            })
            .catch(function (error) {
                piranha.notifications.push({
                    body: error,
                    type: "danger",
                    hide: true
                });

                console.log("error:", error);
            });
        },
        totpFetch: function (path, method, body) {
            var options = { method: method };
            if (method !== "get") {
                options.headers = Object.assign({ "Content-Type": "application/json" }, piranha.utils.antiForgeryHeaders());
                options.body = JSON.stringify(body);
            }
            return fetch(piranha.baseUrl + "manager/api/totp/user/" + this.userModel.user.id + path, options)
                .then(function (response) {
                    return response.text().then(function (text) {
                        var data = null;
                        try { data = JSON.parse(text); } catch (e) { }
                        if (!response.ok) {
                            throw new Error(typeof data === "string" ? data : "The request could not be completed.");
                        }
                        return data;
                    });
                });
        },
        totpFailed: function (error) {
            this.totpBusy = false;
            piranha.notifications.push({
                body: error.message,
                type: "danger",
                hide: true
            });
        },
        loadTotpStatus: function () {
            var self = this;

            // Stays hidden for viewers who aren't allowed to see the status.
            self.totpFetch("", "get")
                .then(function (result) { self.totpStatus = result; })
                .catch(function (error) { console.log("error:", error); });
        },
        beginTotpEnrollment: function () {
            var self = this;
            var password = window.prompt("Enter your own password to set up an authenticator for this user:");
            if (!password) {
                return;
            }

            self.totpBusy = true;
            self.totpFetch("/enroll", "post", { password: password })
                .then(function (result) {
                    self.totpEnrollment = result;
                    self.totpConfirmCode = "";
                    self.totpBusy = false;
                })
                .catch(self.totpFailed);
        },
        confirmTotpEnrollment: function () {
            var self = this;
            if (self.totpBusy || self.totpConfirmCode.length !== 6) {
                return;
            }

            self.totpBusy = true;
            self.totpFetch("/confirm", "post", { token: self.totpEnrollment.token, code: self.totpConfirmCode })
                .then(function (result) {
                    self.totpStatus = result;
                    self.totpEnrollment = null;
                    self.totpBusy = false;

                    piranha.notifications.push({
                        body: "The authenticator app was confirmed.",
                        type: "success",
                        hide: true
                    });
                })
                .catch(self.totpFailed);
        },
        cancelTotpEnrollment: function () {
            this.totpEnrollment = null;
            this.totpConfirmCode = "";
        },
        revokeTotp: function () {
            var self = this;

            piranha.alert.open({
                title: piranha.resources.texts.delete,
                body: "Are you sure you want to remove this user's authenticator app?",
                confirmCss: "btn-danger",
                confirmIcon: "fas fa-trash",
                confirmText: piranha.resources.texts.delete,
                onConfirm: function () {
                    var password = window.prompt("Enter your own password to remove this user's authenticator:");
                    if (!password) {
                        return;
                    }

                    self.totpFetch("", "delete", { password: password })
                        .then(function () {
                            self.totpStatus = { enrolled: false, confirmedAt: null };
                        })
                        .catch(self.totpFailed);
                }
            });
        },
        remove: function (userId) {
            var self = this;

            piranha.alert.open({
                title: piranha.resources.texts.delete,
                body: piranha.resources.texts.deleteUserConfirm,
                confirmCss: "btn-danger",
                confirmIcon: "fas fa-trash",
                confirmText: piranha.resources.texts.delete,
                onConfirm: function () {
                    var ok = false;
                    fetch(piranha.baseUrl + "manager/user/delete", {
                        method: "delete",
                        headers: piranha.utils.antiForgeryHeaders(),
                        body: JSON.stringify(userId)
                    })
                    .then(function (response) {
                        ok = response.ok;
                        return response.json();
                    })
                    .then(function (result) {
                        piranha.notifications.push(result.status);
                        if (ok) {
                            window.location = piranha.baseUrl + "manager/users/?d=1";
                        }
                    })
                    .catch(function (error) {
                        console.log("error:", error);

                        piranha.notifications.push({
                            body: error,
                            type: "danger",
                            hide: true
                        });
                    });
                }
            });
        }
    }
});
