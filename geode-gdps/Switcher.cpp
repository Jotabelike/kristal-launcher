#include <Geode/Geode.hpp>
#include <Geode/modify/AppDelegate.hpp>
#include <Geode/modify/CCHttpClient.hpp>
#include <Geode/modify/GManager.hpp>
#include <Geode/modify/MenuLayer.hpp>
#include <Geode/modify/MusicDownloadManager.hpp>
#include <algorithm>
#include <atomic>
#include <filesystem>

using namespace geode::prelude;

namespace {
    std::atomic<bool> privateGameSave = false;
    bool applyPrivateBorderless = false;

    struct Server {
        std::string url;
        std::string saveFolder;
        std::string error;
    };

    bool validFolder(std::string_view folder) {
        return !folder.empty() && folder.size() <= 160 && folder.back() != '.' &&
            std::ranges::all_of(folder, [](char c) {
                return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.';
            });
    }

    Server readServer() {
        auto path = dirs::getModsSaveDir() / "km7dev.gdps-switcher" / "saved.json";
        std::error_code error;
        auto size = std::filesystem::file_size(path.native(), error);
        if (error == std::errc::no_such_file_or_directory) return {};
        if (error || size > 2 * 1024 * 1024)
            return { {}, {}, "Could not read the GDPS settings." };
        auto file = utils::file::readString(path);
        if (!file) return { {}, {}, "Could not read the GDPS settings." };

        auto parsed = matjson::parse(file.unwrap());
        if (!parsed || !parsed.unwrap().isObject()) return { {}, {}, "Invalid GDPS settings." };
        auto& settings = parsed.unwrap();
        auto id = settings["current"].asInt().unwrapOr(-2);
        if (id == -2) return {};
        for (auto const& entry : settings["servers"]) {
            if (entry["id"].asInt().unwrapOr(-1) != id || id < 0) continue;
            auto url = entry["url"].asString().unwrapOr("");
            auto folder = entry["saveDir"].asString().unwrapOr("");
            auto authority = std::string_view(url).substr(url.starts_with("https://") ? 8 : std::min<size_t>(7, url.size()));
            authority = authority.substr(0, authority.find('/'));
            if (!(url.starts_with("https://") || url.starts_with("http://")) || authority.empty() ||
                authority.contains('@') || url.size() > 512 ||
                url.find_first_of("?#\\\r\n\t ") != std::string::npos || !validFolder(folder))
                break;

            auto root = std::filesystem::path(dirs::getSaveDir().native()) / "gdpses";
            auto save = root / folder;
            auto canonical = std::filesystem::weakly_canonical(save, error);
            if (!error && canonical == save) {
                std::filesystem::create_directories(save, error);
                if (!error) {
                    if (!url.ends_with('/')) url += '/';
                    return { std::move(url), "gdpses/" + folder + "/", {} };
                }
            }
            return { {}, {}, "Could not open a separate save folder for this GDPS." };
        }
        return { {}, {}, "The selected GDPS is invalid." };
    }

    Server const& selected() {
        static Server const server = readServer();
        return server;
    }

    std::string redirect(std::string_view url, std::string const& server) {
        constexpr std::string_view origins[] = {
            "https://www.boomlings.com/database/", "http://www.boomlings.com/database/",
            "https://boomlings.com/database/", "http://boomlings.com/database/",
            "https://www.boomlings.com/databas/"
        };
        for (auto origin : origins) {
            if (url.starts_with(origin)) return server + std::string(url.substr(origin.size()));
        }
        return {};
    }
}

class $modify(KristalServerRequests, CCHttpClient) {
    void send(CCHttpRequest* request) {
        auto const& server = selected();
        if (privateGameSave.load(std::memory_order_relaxed) && request && request->getUrl()) {
            auto target = redirect(request->getUrl(), server.url);
            if (!target.empty()) request->setUrl(target.c_str());
        }
        CCHttpClient::send(request);
    }
};

class $modify(KristalServerSaves, GManager) {
    void setup() override {
        auto const& folder = selected().saveFolder;
        bool gameSettings = !folder.empty() && m_fileName == "CCGameManager.dat";
        if (!folder.empty()) {
            if (gameSettings) {
                m_fileName = folder + m_fileName;
                privateGameSave.store(true, std::memory_order_relaxed);
            } else if (m_fileName == "CCLocalLevels.dat") {
                m_fileName = folder + m_fileName;
            }
        }
        GManager::setup();
        if (gameSettings) {
            auto manager = static_cast<GameManager*>(static_cast<GManager*>(this));
            auto key = std::string("gv_") + GameVar::BorderlessFullscreen;
            if (manager->m_valueKeeper && !manager->m_valueKeeper->objectForKey(key))
                manager->setGameVariable(GameVar::BorderlessFullscreen, true);
            applyPrivateBorderless = manager->m_valueKeeper &&
                !manager->getGameVariable(GameVar::WindowedMode) && manager->getGameVariable(GameVar::BorderlessFullscreen);
        }
    }
};

class $modify(KristalServerDisplay, AppDelegate) {
    bool applicationDidFinishLaunching() {
        if (!AppDelegate::applicationDidFinishLaunching()) return false;
        if (applyPrivateBorderless) {
            auto view = CCEGLView::sharedOpenGLView();
            auto manager = GameManager::get();
            if (view && !view->getIsBorderless()) {
                auto app = CCApplication::sharedApplication();
                app->setFullscreen(true);
                app->setBorderless(true);
                view->toggleFullScreen(true, true, manager->getGameVariable(GameVar::BorderlessFix));
            }
            if (view && view->getIsBorderless())
                log::debug("GDPS started in borderless fullscreen.");
        }
        return true;
    }
};

class $modify(KristalServerSongs, MusicDownloadManager) {
    std::string pathForSongFolder(int id) {
        auto const& folder = selected().saveFolder;
        if (!folder.empty()) return (dirs::getSaveDir() / folder).string() + "/";
        return MusicDownloadManager::pathForSongFolder(id);
    }

    std::string pathForSFXFolder(int id) {
        auto const& folder = selected().saveFolder;
        if (!folder.empty()) return (dirs::getSaveDir() / folder).string() + "/";
        return MusicDownloadManager::pathForSFXFolder(id);
    }
};

class $modify(KristalServerNotice, MenuLayer) {
    bool init() {
        if (!MenuLayer::init()) return false;
        static bool shown = false;
        auto const& server = selected();
        if (!shown && !server.error.empty()) {
            shown = true;
            FLAlertLayer::create("Kristal GDPS", server.error, "OK")->show();
        }
        return true;
    }
};
