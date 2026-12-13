// Windows XAML Diagnostics extension for the primary vertical taskbar.
#define NOMINMAX
#include <windows.h>
#include <ocidl.h>
#include <xamlom.h>
#undef GetCurrentTime
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.UI.h>
#include <winrt/Windows.UI.Xaml.h>
#include <winrt/Windows.UI.Xaml.Controls.h>
#include <winrt/Windows.UI.Xaml.Hosting.h>
#include <winrt/Windows.UI.Xaml.Input.h>
#include <winrt/Windows.UI.Xaml.Media.h>
#include <winrt/Windows.UI.Xaml.Automation.h>
#include <winrt/Windows.UI.Core.h>
#include <winrt/Windows.System.Threading.h>
#include <memory>

using namespace winrt;
namespace x = Windows::UI::Xaml;
namespace c = x::Controls;
using Tree = x::Media::VisualTreeHelper;
constexpr GUID panelId{0x78093927,0x36c6,0x43e7,{0xbc,0x91,0xad,0xf9,0xc1,0x71,0x43,0xcb}};

// Only fixed-size numeric values cross the boundary. Codex runs in the host.
struct State {
    LONG alive, layout, show, percent, minutes, click, menu, ticks;
    LONG status, startY, startH, firstY, gridH, error, version, width;
};
struct View {
    HANDLE file = OpenFileMappingW(FILE_MAP_WRITE, FALSE, L"Local\\QuotaPanel.v5");
    State* s = file ? static_cast<State*>(MapViewOfFile(file, FILE_MAP_WRITE, 0, 0, sizeof(State))) : nullptr;
    ~View() { if (s) UnmapViewOfFile(s); if (file) CloseHandle(file); }
    bool active() const { return s && GetTickCount() - DWORD(s->alive) < 15000; }
    void notify(LONG State::*counter) const noexcept {
        if (!active()) return;
        InterlockedIncrement(&(s->*counter));
        if (HANDLE event = OpenEventW(EVENT_MODIFY_STATE, FALSE, L"Local\\QuotaPanel.v5.input")) {
            SetEvent(event);
            CloseHandle(event);
        }
    }
};

static x::FrameworkElement find(x::DependencyObject const& parent, bool start, int depth = 0) {
    if (depth > 10) return nullptr;
    auto n = Tree::GetChildrenCount(parent);
    for (int i = 0; i < n; ++i) {
        auto child = Tree::GetChild(parent, i);
        auto e = child.try_as<x::FrameworkElement>();
        if (!e || e.Visibility() != x::Visibility::Visible) continue;
        if (start && x::Automation::AutomationProperties::GetAutomationId(e) == L"StartButton") return e;
        if (!start && (get_class_name(e) == L"Taskbar.TaskListButton" ||
            x::Automation::AutomationProperties::GetAutomationId(e).starts_with(L"Appid: ")) && e.ActualHeight() > 0) return e;
        if (auto result = find(e, start, depth + 1)) return result;
    }
    return nullptr;
}

struct Panel {
    weak_ref<c::Grid> root;
    weak_ref<x::FrameworkElement> start, first, list;
    x::Thickness oldStart{}, oldList{};
    bool localStart{}, localList{};
    int mode{};
    c::StackPanel block{nullptr};
    c::TextBlock percent{nullptr}, time{nullptr};
    x::DispatcherTimer timer;
    event_token tick{};
    explicit Panel(c::Grid const& grid) : root(grid) {}

    void hide() {
        if (!block) return;
        if (auto grid = root.get()) {
            uint32_t index;
            if (grid.Children().IndexOf(block, index)) grid.Children().RemoveAt(index);
        }
        block = nullptr;
        percent = time = nullptr;
    }
    static void restore(x::FrameworkElement const& e, x::Thickness margin, bool local) {
        if (!e) return;
        if (local) e.Margin(margin);
        else e.ClearValue(x::FrameworkElement::MarginProperty());
    }
    void undo() {
        hide();
        if (!mode) return;
        restore(start.get(), oldStart, localStart);
        if (mode == 2) restore(list.get(), oldList, localList);
        mode = 0;
    }
    void reserve(int requested, x::FrameworkElement const& button) {
        undo();
        if (!requested) return;
        auto container = Tree::GetParent(button).as<x::FrameworkElement>();
        list = container;
        oldStart = button.Margin();
        oldList = container.Margin();
        auto property = x::FrameworkElement::MarginProperty();
        localStart = button.ReadLocalValue(property) != x::DependencyProperty::UnsetValue();
        localList = container.ReadLocalValue(property) != x::DependencyProperty::UnsetValue();
        mode = requested;
        auto margin = oldStart;
        margin.Bottom += 32;
        if (requested == 2) {
            auto pad = oldList;
            pad.Top += 32;
            container.Margin(pad);
            margin.Top -= 32;
        }
        button.Margin(margin);
    }
    static c::TextBlock line() {
        c::TextBlock t;
        t.FontFamily(x::Media::FontFamily(L"Segoe UI"));
        t.FontSize(13);
        t.LineHeight(15);
        t.LineStackingStrategy(x::LineStackingStrategy::BlockLineHeight);
        t.TextAlignment(x::TextAlignment::Center);
        t.Foreground(x::Media::SolidColorBrush(Windows::UI::Colors::White()));
        return t;
    }
    void draw(c::Grid const& grid, double top, State const& s) {
        if (!block) {
            block = c::StackPanel();
            block.Name(L"QuotaPanel");
            x::Automation::AutomationProperties::SetAutomationId(block, L"QuotaPanel");
            block.HorizontalAlignment(x::HorizontalAlignment::Left);
            block.VerticalAlignment(x::VerticalAlignment::Top);
            block.Height(32);
            block.Background(x::Media::SolidColorBrush(Windows::UI::Colors::Transparent()));
            c::Grid::SetColumnSpan(block, 16);
            c::Grid::SetRowSpan(block, 16);
            c::Canvas::SetZIndex(block, 100);
            percent = line();
            percent.Margin({0,1,0,0});
            time = line();
            block.Children().Append(percent);
            block.Children().Append(time);
            block.Tapped([](auto&&, x::Input::TappedRoutedEventArgs const& e) noexcept {
                try { e.Handled(true); View{}.notify(&State::click); } catch (...) {}
            });
            block.RightTapped([](auto&&, x::Input::RightTappedRoutedEventArgs const& e) noexcept {
                try { e.Handled(true); View{}.notify(&State::menu); } catch (...) {}
            });
            grid.Children().Append(block);
        }
        block.Width(grid.ActualWidth());
        block.Margin({0,top,0,0});
        auto pct = s.percent < 0 ? hstring(L"…") : to_hstring(int(s.percent)) + L"%";
        auto left = s.minutes < 0 ? hstring(L"--:--") : to_hstring(int(s.minutes / 60)) +
            (s.minutes % 60 < 10 ? L":0" : L":") + to_hstring(int(s.minutes % 60));
        if (percent.Text() != pct) percent.Text(pct);
        if (time.Text() != left) time.Text(left);
    }
    void update() noexcept {
        View v;
        try {
            auto grid = root.get();
            if (!grid || !grid.IsLoaded()) {
                undo();
                timer.Stop();
                timer.Tick(tick);
                return;
            }
            if (!v.active() || grid.ActualHeight() <= grid.ActualWidth()) {
                undo();
                timer.Interval(std::chrono::seconds(1));
                return;
            }
            auto& s = *v.s;
            InterlockedIncrement(&s.ticks);
            s.gridH = LONG(grid.ActualHeight());
            s.width = LONG(grid.ActualWidth());
            s.status = 3;
            auto b = start.get();
            if (!b || !b.IsLoaded()) {
                undo();
                b = find(grid, true);
                if (!b) return;
                start = b;
            }
            auto item = first.get();
            if (!item || !item.IsLoaded() || item.Visibility() != x::Visibility::Visible) {
                item = find(grid, false);
                first = item;
            }
            int requested = s.layout == 1 || s.layout == 2 ? s.layout : 0;
            if (requested != mode) { reserve(requested, b); return; }
            auto y = b.TransformToVisual(grid).TransformPoint({0,0}).Y;
            auto bottom = y + b.ActualHeight();
            auto appY = item ? item.TransformToVisual(grid).TransformPoint({0,0}).Y : -1;
            s.startY = LONG(y);
            s.startH = LONG(b.ActualHeight());
            s.firstY = LONG(appY);
            s.status = 4;
            if (!mode || !s.show || y < -1 || bottom < 25 || bottom > 80 ||
                (appY >= 0 && appY < bottom + 31)) {
                hide();
                return;
            }
            draw(grid, bottom, s);
            s.status = 5;
        } catch (...) {
            if (v.s) v.s->error = to_hresult();
            try { undo(); } catch (...) {}
        }
    }
};

struct Observer : implements<Observer, IVisualTreeServiceCallback2, non_agile> {
    com_ptr<IXamlDiagnostics> diagnostics;
    DWORD primary = GetWindowThreadProcessId(FindWindowW(L"Shell_TrayWnd", nullptr), nullptr);
    static void report(const wchar_t* kind, const wchar_t* name) noexcept {
        View v;
        if (!v.s || v.s->status >= 2) return;
        auto p = static_cast<wchar_t*>(MapViewOfFile(v.file, FILE_MAP_WRITE,0,0,65536));
        if (!p) return;
        auto index = InterlockedIncrement(&v.s->width);
        if (index > 0 && index < 256)
            swprintf_s(p + 128 * index, 128, L"%lu %.72s %.36s", GetCurrentThreadId(), kind, name ? name : L"");
        UnmapViewOfFile(p);
    }
    explicit Observer(com_ptr<IXamlDiagnostics> d) : diagnostics(std::move(d)) {}
    HRESULT STDMETHODCALLTYPE OnElementStateChanged(InstanceHandle, VisualElementState, LPCWSTR) noexcept override {
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE OnVisualTreeChange(ParentChildRelation, VisualElement e, VisualMutationType change) noexcept override {
        if (change != Add || !e.Type) return S_OK;
        bool relevant = wcsstr(e.Type, L"Taskbar") || wcsstr(e.Type,L"Grid") || wcsstr(e.Type,L"XamlSource") ||
                wcsstr(e.Type,L"Repeater") || wcsstr(e.Type,L"TaskList");
        if (!relevant) { if (GetCurrentThreadId() == primary) report(e.Type, nullptr); return S_OK; }
        static thread_local weak_ref<c::Grid> activeGrid;
        try {
            View v;
            if (activeGrid.get()) return S_OK;
            report(e.Type, nullptr);
            Windows::Foundation::IInspectable object{nullptr};
            check_hresult(diagnostics->GetIInspectableFromHandle(e.Handle, reinterpret_cast<::IInspectable**>(put_abi(object))));
            auto element = object.try_as<x::FrameworkElement>();
            if (auto source = object.try_as<x::Hosting::DesktopWindowXamlSource>())
                element = source.Content().try_as<x::FrameworkElement>();
            if (!element) return S_OK;
            report(get_class_name(element).c_str(),element.Name().c_str());
            auto grid = element.try_as<c::Grid>();
            for (auto it = element; it; it = Tree::GetParent(it).try_as<x::FrameworkElement>()) {
                if (it.Name() == L"RootGrid") grid = it.try_as<c::Grid>();
                if (it.Name() == L"TaskbarFrame" || get_class_name(it) == L"Taskbar.TaskbarFrame") {
                    if (!grid) grid = it.FindName(L"RootGrid").try_as<c::Grid>();
                    break;
                }
            }
            if (!grid || grid.Name() != L"RootGrid") return S_OK;
            auto parent = Tree::GetParent(grid).try_as<x::FrameworkElement>();
            if (!parent || (get_class_name(parent) != L"Taskbar.TaskbarFrame" &&
                parent.Name() != L"TaskbarFrame" && !grid.FindName(L"TaskbarFrameRepeater"))) return S_OK;
            if (GetCurrentThreadId() != primary && grid.ActualWidth() >= grid.ActualHeight()) return S_OK;
            activeGrid = grid;
            auto panel = std::make_shared<Panel>(grid);
            panel->timer.Interval(std::chrono::milliseconds(500));
            panel->tick = panel->timer.Tick([panel](auto&&, auto&&) noexcept { panel->update(); });
            panel->timer.Start();
            if (v.s) v.s->status = 2;
        } catch (...) {
            View v;
            if (v.s) v.s->error = to_hresult();
        }
        return S_OK;
    }
};

struct Site : implements<Site,IObjectWithSite> {
    com_ptr<IUnknown> site;
    HRESULT STDMETHODCALLTYPE SetSite(IUnknown* value) noexcept override {
        try {
            site.copy_from(value);
            if (!value) return S_OK;
            auto service = site.as<IVisualTreeService3>();
            auto watcher = make_self<Observer>(site.as<IXamlDiagnostics>());
            View v;
            if (v.s) v.s->status = 1;
            Windows::System::Threading::ThreadPool::RunAsync([service, watcher](auto&&) noexcept {
                auto result = service->AdviseVisualTreeChange(watcher.get());
                if (SUCCEEDED(result)) service->UnadviseVisualTreeChange(watcher.get());
                if (FAILED(result)) { View view; if (view.s) view.s->error = result; }
            });
            return S_OK;
        } catch (...) { return to_hresult(); }
    }
    HRESULT STDMETHODCALLTYPE GetSite(REFIID id, void** result) noexcept override {
        return site ? site->QueryInterface(id,result) : E_FAIL;
    }
};
struct Factory : implements<Factory,IClassFactory> {
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID id, void** result) noexcept override {
        if (outer) return CLASS_E_NOAGGREGATION;
        try { return make_self<Site>()->QueryInterface(id,result); } catch (...) { return to_hresult(); }
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL) noexcept override { return S_OK; }
};
#pragma comment(linker, "/EXPORT:DllGetClassObject=PanelClassFactory,PRIVATE")
extern "C" HRESULT __stdcall PanelClassFactory(REFCLSID cls, REFIID id, void** result) noexcept {
    if (cls != panelId) return CLASS_E_CLASSNOTAVAILABLE;
    try { return make_self<Factory>()->QueryInterface(id,result); } catch (...) { return to_hresult(); }
}
