#include <Geode/Geode.hpp>
#include <Geode/modify/GJAccountManager.hpp>
#include <Geode/modify/MenuLayer.hpp>
#include <Geode/modify/NotificationsPage.hpp>
#include <Geode/utils/file.hpp>

#include <ShlObj.h>

using namespace geode::prelude;

namespace {
    constexpr std::uintmax_t maxSnapshotBytes = 512 * 1024;
    constexpr std::size_t maxCachedPages = 50;

    std::filesystem::path snapshotPath() {
        PWSTR localAppData = nullptr;
        if (FAILED(SHGetKnownFolderPath(FOLDERID_LocalAppData, 0, nullptr, &localAppData))) {
            return {};
        }
        std::filesystem::path path(localAppData);
        CoTaskMemFree(localAppData);
        return path / L"Kristal Launcher" / L"notifications.game.json";
    }

    class NotificationSnapshot {
    public:
        void accountChanged(int account) {
            if (path.empty() || account == owner) return;

            owner = account;
            snapshot = matjson::Value::object();
            std::error_code error;
            std::filesystem::remove(path, error);
            if (error) log::warn("Could not clear the previous Kristal notification snapshot: {}", error.message());
        }

        void savePage(int account, int index, int total, int pageSize, CCArray* notifications) {
            accountChanged(account);
            if (path.empty() || account <= 0 || index < 0 || total < 0 || pageSize < 1 || pageSize > 100 ||
                (total == 0 ? index != 0 : static_cast<long long>(index) * pageSize >= total)) {
                return;
            }

            auto entries = matjson::Value::array();
            if (notifications) {
                for (auto notification : CCArrayExt<GJNotification*>(notifications)) {
                    if (!notification || entries.size() >= static_cast<std::size_t>(pageSize)) break;

                    auto entry = matjson::Value::object();
                    entry["title"] = notification->m_title;
                    entry["description"] = notification->m_body;
                    entry["age"] = notification->m_age;
                    entry["badge"] = notification->m_showBadge;
                    entries.push(std::move(entry));
                }
            }
            if (total > 0 && entries.size() == 0) return;

            auto pageKey = std::to_string(index);
            auto updated = snapshot;
            if (updated["total"].asInt().unwrapOr(-1) != total ||
                updated["pageSize"].asInt().unwrapOr(-1) != pageSize || !updated["pages"].isObject() ||
                (updated["pages"].size() >= maxCachedPages && !updated["pages"].contains(pageKey))) {
                updated["pages"] = matjson::Value::object();
            }
            updated["format"] = 1;
            updated["owner"] = owner;
            updated["total"] = total;
            updated["pageSize"] = pageSize;
            updated["pages"][pageKey] = std::move(entries);

            std::string payload = updated.dump(matjson::NO_INDENTATION);
            if (payload.size() > maxSnapshotBytes) return;

            std::error_code error;
            std::filesystem::create_directories(path.parent_path(), error);
            if (error) {
                log::warn("Could not create the Kristal notification directory: {}", error.message());
                return;
            }
            auto result = geode::utils::file::writeStringSafe(asp::fs::Path::fromWide(path.native()), payload);
            if (!result) {
                log::warn("Could not save the Kristal notification snapshot: {}", result.unwrapErr());
                return;
            }
            snapshot = std::move(updated);
        }

        NotificationSnapshot() {
            if (path.empty()) return;

            std::error_code error;
            auto length = std::filesystem::file_size(path, error);
            if (error || length > maxSnapshotBytes) return;

            auto result = geode::utils::file::readJson(asp::fs::Path::fromWide(path.native()));
            if (!result) return;

            auto cached = result.unwrap();
            auto cachedOwner = cached["owner"].asInt().unwrapOr(0);
            if (cached["format"].asInt().unwrapOr(0) == 1 && cachedOwner > 0 && cachedOwner <= INT_MAX) {
                owner = static_cast<int>(cachedOwner);
                snapshot = std::move(cached);
            }
        }

    private:
        const std::filesystem::path path = snapshotPath();
        int owner = -1;
        matjson::Value snapshot = matjson::Value::object();
    };

    NotificationSnapshot& notificationSnapshot() {
        static NotificationSnapshot snapshot;
        return snapshot;
    }
}

class $modify(KristalNotificationsPage, NotificationsPage) {
    void setupBrowser(CCArray* notifications) {
        NotificationsPage::setupBrowser(notifications);
        auto loaded = notifications ? notifications : m_notifications;
        if (loaded && (notifications || (m_totalNotifications == 0 && loaded->count() == 0))) {
            notificationSnapshot().savePage(GJAccountManager::get()->m_accountID,
                m_page, m_totalNotifications, m_pageSize, loaded);
        }
    }
};

class $modify(KristalNotificationMenu, MenuLayer) {
    bool init() {
        if (!MenuLayer::init()) return false;
        notificationSnapshot().accountChanged(GJAccountManager::get()->m_accountID);
        return true;
    }
};

class $modify(KristalNotificationAccount, GJAccountManager) {
    void unlinkFromAccount() {
        GJAccountManager::unlinkFromAccount();
        notificationSnapshot().accountChanged(0);
    }
};
