// Read-only renderer. No shell, external viewers, links, form actions or scripts.
#define NOMINMAX
#include <windows.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Storage.Streams.h>
#include <winrt/Windows.Data.Pdf.h>
#include <winrt/Windows.Graphics.Imaging.h>
#include <algorithm>

using namespace winrt;
using namespace Windows::Data::Pdf;
using namespace Windows::Storage::Streams;
using namespace Windows::Graphics::Imaging;

static void sendPixels(void const* bytes, DWORD n) {
    DWORD done = 0;
    if (!WriteFile(GetStdHandle(STD_OUTPUT_HANDLE), bytes, n, &done, nullptr) || done != n)
        throw hresult_error(E_FAIL);
}

int wmain(int argc, wchar_t** argv) try {
    if (argc != 5) return 2;
    init_apartment(apartment_type::multi_threaded);
    uint32_t index = std::wcstoul(argv[2], nullptr, 10);
    uint32_t side = std::wcstoul(argv[3], nullptr, 10);
    if (!side || side > 4096) return 3;
    bool pdf = wcscmp(argv[4], L"pdf") == 0;
    if (!pdf && wcscmp(argv[4], L"tiff") != 0) return 4;
    handle file{ CreateFileW(argv[1], GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
        FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_SEQUENTIAL_SCAN, nullptr) };
    BY_HANDLE_FILE_INFORMATION info{};
    if (!file || !GetFileInformationByHandle(file.get(), &info) ||
        (info.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) || info.nFileSizeHigh ||
        info.nFileSizeLow > (128u << 20)) return 5;
    InMemoryRandomAccessStream input;
    DataWriter writer(input);
    uint8_t buf[65536];
    for (DWORD left = info.nFileSizeLow; left;) {
        DWORD n = 0;
        if (!ReadFile(file.get(), buf, std::min<DWORD>(left, sizeof buf), &n, nullptr) || !n) return 6;
        writer.WriteBytes(array_view<uint8_t const>(buf, buf + n));
        left -= n;
    }
    if (writer.StoreAsync().get() != info.nFileSizeLow) return 7;
    writer.DetachStream();
    input.Seek(0);
    uint32_t pages = 0;
    InMemoryRandomAccessStream rendered;
    BitmapDecoder decoder{nullptr};
    if (pdf) {
        auto doc = PdfDocument::LoadFromStreamAsync(input).get();
        pages = doc.PageCount();
        if (pages > 10000 || index >= pages || doc.IsPasswordProtected()) return 8;
        auto page = doc.GetPage(index);
        auto size = page.Size();
        if (!(size.Width > 0 && size.Height > 0 && size.Width < 100000 && size.Height < 100000)) return 9;
        PdfPageRenderOptions options;
        if (size.Width >= size.Height) options.DestinationWidth(side);
        else options.DestinationHeight(side);
        options.BitmapEncoderId(BitmapEncoder::PngEncoderId());
        page.RenderToStreamAsync(rendered, options).get();
        page.Close();
        rendered.Seek(0);
        decoder = BitmapDecoder::CreateAsync(BitmapDecoder::PngDecoderId(), rendered).get();
    } else {
        decoder = BitmapDecoder::CreateAsync(BitmapDecoder::TiffDecoderId(), input).get();
        pages = decoder.FrameCount();
        if (pages > 256 || index >= pages) return 10;
    }
    auto frame = decoder.GetFrameAsync(pdf ? 0 : index).get();
    auto w = frame.PixelWidth(), h = frame.PixelHeight();
    if (!w || !h || uint64_t(w) * h > 100000000) return 11;
    double scale = std::min(1., double(side) / std::max(w,h));
    w = std::max(1u, uint32_t(w * scale)); h = std::max(1u, uint32_t(h * scale));
    BitmapTransform transform;
    transform.ScaledWidth(w); transform.ScaledHeight(h);
    auto b = frame.GetPixelDataAsync(BitmapPixelFormat::Bgra8, BitmapAlphaMode::Ignore, transform,
        ExifOrientationMode::IgnoreExifOrientation, ColorManagementMode::DoNotColorManage).get().DetachPixelData();
    if (b.size() != w * h * 4) return 12;
    uint32_t header[] = { 0x30524346, pages, w, h };
    sendPixels(header, sizeof header);
    sendPixels(b.data(), b.size());
    return 0;
} catch (...) { return 1; }
