// Paketna analiza senzorskih meritev (mobileSensorReadings): razbitje -> posiljanje -> procesiranje -> zbiranje -> prikaz.
// Rank 0 bere meritve iz MongoDB v paketih (sensor_tasks.py export, vec bralcev hkrati). Vsak prebran paket
// takoj dobi prost proces (dispatch.hpp), zato branje iz baze in racunanje tecejo hkrati.
// Vsak proces za vsako napravo v paketu izracuna delne rezultate (OpenMP po napravah), rank 0 jih zdruzi
// in porocilo shrani v MongoDB (sensorAnalyses), od koder ga prikaze aplikacija Hribovc.
//
// Mobilna aplikacija meri pospesek 2-krat na sekundo (v enotah g), kar je premalo za stetje korakov.
// Zato analiza uporablja jakost gibanja: razprsenost velikosti pospeska v kratkem oknu.
#include "dispatch.hpp"

#include <omp.h>

#include <algorithm>
#include <cmath>
#include <cstring>
#include <ctime>
#include <limits>
#include <map>
#include <numeric>

using namespace dispatch;

constexpr double G = 9.80665;
constexpr double GAP_S = 60;          // vecja luknja med meritvami = nov zajem
constexpr double MAX_SAMPLE_S = 5;    // najvec toliko casa se pripise eni meritvi
constexpr double STILL_STD = 0.02;    // [g] pod tem je mirovanje
constexpr double INTENSE_STD = 0.12;  // [g] nad tem je intenzivno gibanje
constexpr size_t ACTIVITY_WINDOW = 10; // meritev na vsako stran (pri 2 Hz okoli 10 s)
constexpr double SHOCK_G = 2.5;       // sunek
constexpr double FALL_STILL_S = 10;   // po sunku vsaj toliko mirovanja v FALL_WINDOW_S = mozen padec
constexpr double FALL_WINDOW_S = 30;
constexpr double PAUSE_S = 60;        // daljse mirovanje steje kot postanek
constexpr double GPS_STEP_M = 10;     // manjsi premiki so sum GPS
constexpr size_t GPS_SMOOTH = 10;     // lokacij na vsako stran pri glajenju (pri 2 Hz okoli 10 s)
constexpr double GPS_MAX_SPEED = 15;  // [m/s] hitrejsi preskoki so napaka GPS
constexpr int MAX_EVENTS = 50;
const double NaN = std::numeric_limits<double>::quiet_NaN();

struct Event {
    double t, lat, lon, peak;
};

// Delni rezultat za eno napravo v enem paketu.
struct Part {
    int device = 0;
    long n = 0;
    double sum = 0, sum2 = 0, max_g = 0;
    double still = 0, walk = 0, intense = 0;
    long shocks = 0, falls = 0, pauses = 0, sessions = 0;
    double longest_pause = 0, distance = 0, max_speed = 0, moving = 0;
    double t0 = NaN, t1 = NaN;                     // prva in zadnja meritev
    double ft = NaN, flat = NaN, flon = NaN;       // prva lokacija
    double lt = NaN, llat = NaN, llon = NaN;       // zadnja lokacija
    std::vector<Event> events;
};

static double haversine(double lat1, double lon1, double lat2, double lon2) {
    const double r = 6371000, p = M_PI / 180;
    const double a = std::pow(std::sin((lat2 - lat1) * p / 2), 2) +
                     std::cos(lat1 * p) * std::cos(lat2 * p) * std::pow(std::sin((lon2 - lon1) * p / 2), 2);
    return 2 * r * std::asin(std::sqrt(std::min(1.0, a)));
}

// Analiza zaporedja meritev ene naprave (urejenega po casu).
static Part analyse(int device, const std::vector<const double*>& rows) {
    Part part;
    part.device = device;
    const size_t n = rows.size();
    std::vector<double> t(n), m(n), lat(n), lon(n);
    for (size_t i = 0; i < n; ++i) {
        const double* r = rows[i];
        t[i] = r[1];
        m[i] = std::sqrt(r[2] * r[2] + r[3] * r[3] + r[4] * r[4]);
        lat[i] = r[5];
        lon[i] = r[6];
    }

    // enote: g (mobilna aplikacija) ali m/s^2 (mediana okoli 9,8)
    std::vector<double> sorted = m;
    std::nth_element(sorted.begin(), sorted.begin() + n / 2, sorted.end());
    if (sorted[n / 2] > 4) for (auto& value : m) value /= G;

    // glajenje z mediano petih meritev (odstrani posamezne skoke), nato razprsenost v oknu 2*ACTIVITY_WINDOW+1
    std::vector<double> smooth(n);
    for (size_t i = 0; i < n; ++i) {
        double window[5];
        int k = 0;
        for (size_t j = i >= 2 ? i - 2 : 0; j <= std::min(n - 1, i + 2); ++j) window[k++] = m[j];
        std::nth_element(window, window + k / 2, window + k);
        smooth[i] = window[k / 2];
    }
    std::vector<double> prefix(n + 1, 0), prefix2(n + 1, 0);
    for (size_t i = 0; i < n; ++i) {
        prefix[i + 1] = prefix[i] + smooth[i];
        prefix2[i + 1] = prefix2[i] + smooth[i] * smooth[i];
    }
    std::vector<int> level(n);  // 0 mirovanje, 1 hoja, 2 intenzivno
    for (size_t i = 0; i < n; ++i) {
        const size_t a = i >= ACTIVITY_WINDOW ? i - ACTIVITY_WINDOW : 0, b = std::min(n, i + ACTIVITY_WINDOW + 1);
        const double count = double(b - a), mean = (prefix[b] - prefix[a]) / count;
        const double sd = std::sqrt(std::max(0.0, (prefix2[b] - prefix2[a]) / count - mean * mean));
        level[i] = sd < STILL_STD ? 0 : sd < INTENSE_STD ? 1 : 2;
    }

    part.n = static_cast<long>(n);
    part.t0 = t.front();
    part.t1 = t.back();
    part.sessions = 1;
    double pause = 0, last_shock = -1e18, last_lat = NaN, last_lon = NaN;
    for (size_t i = 0; i < n; ++i) {
        part.sum += m[i];
        part.sum2 += m[i] * m[i];
        part.max_g = std::max(part.max_g, m[i]);
        if (!std::isnan(lat[i]) && !std::isnan(lon[i])) {
            last_lat = lat[i];
            last_lon = lon[i];
        }

        // cas po vrstah gibanja in postanki
        const double dt = i + 1 < n ? t[i + 1] - t[i] : 0;
        if (dt > GAP_S) ++part.sessions;
        const double share = dt > GAP_S ? 0 : std::min(dt, MAX_SAMPLE_S);
        (level[i] == 0 ? part.still : level[i] == 1 ? part.walk : part.intense) += share;
        if (level[i] == 0 && dt <= GAP_S) {
            pause += share;
        } else {
            if (pause >= PAUSE_S) ++part.pauses;
            part.longest_pause = std::max(part.longest_pause, pause);
            pause = 0;
        }

        // sunki in mozni padci (sunek, nato mirovanje)
        if (m[i] >= SHOCK_G && t[i] - last_shock > 2) {
            last_shock = t[i];
            ++part.shocks;
            double still_since = NaN;
            for (size_t j = i + 1; j < n && t[j] <= t[i] + FALL_WINDOW_S; ++j) {
                if (level[j] != 0) {
                    still_since = NaN;
                } else if (std::isnan(still_since)) {
                    still_since = t[j];
                } else if (t[j] - still_since >= FALL_STILL_S) {
                    ++part.falls;
                    if (part.events.size() < MAX_EVENTS) part.events.push_back({t[i], last_lat, last_lon, m[i]});
                    break;
                }
            }
        }
    }
    if (pause >= PAUSE_S) ++part.pauses;
    part.longest_pause = std::max(part.longest_pause, pause);

    // glajenje lokacij: drsece povprecje GPS_SMOOTH sosednjih lokacij istega zajema (zmanjsa sum GPS)
    std::vector<size_t> fixes;
    for (size_t i = 0; i < n; ++i) {
        if (!std::isnan(lat[i]) && !std::isnan(lon[i])) fixes.push_back(i);
    }
    std::vector<double> slat(lat), slon(lon);
    for (size_t k = 0; k < fixes.size(); ++k) {
        double sum_lat = 0, sum_lon = 0;
        int count = 0;
        const double tk = t[fixes[k]];
        for (size_t j = k >= GPS_SMOOTH ? k - GPS_SMOOTH : 0; j < std::min(fixes.size(), k + GPS_SMOOTH + 1); ++j) {
            if (std::abs(t[fixes[j]] - tk) > GAP_S) continue;
            sum_lat += lat[fixes[j]];
            sum_lon += lon[fixes[j]];
            ++count;
        }
        slat[fixes[k]] = sum_lat / count;
        slon[fixes[k]] = sum_lon / count;
    }
    lat.swap(slat);
    lon.swap(slon);

    // razdalja po GPS: premiki od zadnje sprejete tocke, vecji od suma, brez nemogocih preskokov
    double at = NaN, alat = NaN, alon = NaN;
    for (size_t i : fixes) {
        if (std::isnan(part.ft)) part.ft = t[i], part.flat = lat[i], part.flon = lon[i];
        part.lt = t[i], part.llat = lat[i], part.llon = lon[i];
        if (std::isnan(at) || t[i] - at > GAP_S * 5) {
            at = t[i], alat = lat[i], alon = lon[i];
            continue;
        }
        const double d = haversine(alat, alon, lat[i], lon[i]);
        if (d < GPS_STEP_M) continue;
        const double dt = t[i] - at;
        if (dt > 0 && d / dt <= GPS_MAX_SPEED) {
            part.distance += d;
            part.moving += dt;
            if (dt >= 5) part.max_speed = std::max(part.max_speed, d / dt);
        }
        at = t[i], alat = lat[i], alon = lon[i];
    }
    return part;
}

static std::string serialize(const std::vector<Part>& parts) {
    std::ostringstream out;
    out.precision(17);
    for (const auto& p : parts) {
        out << "P " << p.device << ' ' << p.n << ' ' << p.sum << ' ' << p.sum2 << ' ' << p.max_g << ' '
            << p.still << ' ' << p.walk << ' ' << p.intense << ' ' << p.shocks << ' ' << p.falls << ' '
            << p.pauses << ' ' << p.sessions << ' ' << p.longest_pause << ' ' << p.distance << ' '
            << p.max_speed << ' ' << p.moving << ' ' << p.t0 << ' ' << p.t1 << ' ' << p.ft << ' ' << p.flat
            << ' ' << p.flon << ' ' << p.lt << ' ' << p.llat << ' ' << p.llon << '\n';
        for (const auto& e : p.events) {
            out << "E " << p.device << ' ' << e.t << ' ' << e.lat << ' ' << e.lon << ' ' << e.peak << '\n';
        }
    }
    return out.str();
}

static double read_number(std::istringstream& in) {
    std::string token;
    in >> token;
    return std::strtod(token.c_str(), nullptr);  // razume tudi "nan"
}

static void parse(const std::string& text, std::map<int, std::vector<Part>>& parts) {
    std::istringstream lines(text);
    std::string line;
    while (std::getline(lines, line)) {
        std::istringstream in(line);
        std::string kind;
        in >> kind;
        const int device = static_cast<int>(read_number(in));
        if (kind == "P") {
            Part p;
            p.device = device;
            double* fields[] = {&p.sum, &p.sum2, &p.max_g, &p.still, &p.walk, &p.intense};
            p.n = static_cast<long>(read_number(in));
            for (double* field : fields) *field = read_number(in);
            long* counts[] = {&p.shocks, &p.falls, &p.pauses, &p.sessions};
            for (long* count : counts) *count = static_cast<long>(read_number(in));
            double* rest[] = {&p.longest_pause, &p.distance, &p.max_speed, &p.moving, &p.t0, &p.t1,
                              &p.ft, &p.flat, &p.flon, &p.lt, &p.llat, &p.llon};
            for (double* field : rest) *field = read_number(in);
            parts[device].push_back(p);
        } else if (kind == "E" && !parts[device].empty()) {
            Event e{read_number(in), read_number(in), read_number(in), read_number(in)};
            parts[device].back().events.push_back(e);
        }
    }
}

// Zdruzi delne rezultate ene naprave (iz razlicnih paketov) v enega.
static Part merge(std::vector<Part> parts) {
    std::sort(parts.begin(), parts.end(), [](const Part& a, const Part& b) { return a.t0 < b.t0; });
    Part total = parts.front();
    for (size_t i = 1; i < parts.size(); ++i) {
        const Part& p = parts[i];
        total.n += p.n;
        total.sum += p.sum;
        total.sum2 += p.sum2;
        total.max_g = std::max(total.max_g, p.max_g);
        total.still += p.still;
        total.walk += p.walk;
        total.intense += p.intense;
        total.shocks += p.shocks;
        total.falls += p.falls;
        total.pauses += p.pauses;
        total.sessions += p.sessions - (p.t0 - total.t1 <= GAP_S ? 1 : 0);  // isti zajem se nadaljuje
        total.longest_pause = std::max(total.longest_pause, p.longest_pause);
        total.distance += p.distance;
        total.moving += p.moving;
        total.max_speed = std::max(total.max_speed, p.max_speed);
        // premik med zadnjo lokacijo prejsnjega in prvo lokacijo naslednjega paketa
        if (!std::isnan(total.lt) && !std::isnan(p.ft) && p.ft - total.lt <= GAP_S && p.ft > total.lt) {
            const double d = haversine(total.llat, total.llon, p.flat, p.flon);
            if (d >= GPS_STEP_M && d / (p.ft - total.lt) <= GPS_MAX_SPEED) {
                total.distance += d;
                total.moving += p.ft - total.lt;
            }
        }
        total.t1 = std::max(total.t1, p.t1);
        if (!std::isnan(p.lt)) total.lt = p.lt, total.llat = p.llat, total.llon = p.llon;
        if (std::isnan(total.ft)) total.ft = p.ft, total.flat = p.flat, total.flon = p.flon;
        for (const auto& e : p.events) {
            if (total.events.size() < MAX_EVENTS) total.events.push_back(e);
        }
    }
    return total;
}

static std::string iso_time(double seconds) {
    const time_t whole = static_cast<time_t>(seconds);
    char text[32];
    std::strftime(text, sizeof text, "%Y-%m-%dT%H:%M:%SZ", std::gmtime(&whole));
    return text;
}

static std::string json_number(double value, int decimals = 3) {
    return std::isfinite(value) ? fixed(value, decimals) : "null";
}

int main(int argc, char** argv) {
    int provided = 0;
    MPI_Init_thread(&argc, &argv, MPI_THREAD_FUNNELED, &provided);
    int rank = 0, size = 1;
    MPI_Comm_rank(MPI_COMM_WORLD, &rank);
    MPI_Comm_size(MPI_COMM_WORLD, &size);
    // Privzeto ena nit na proces; vec z: mpirun -x OMP_NUM_THREADS=2 ...
    const int threads = std::getenv("OMP_NUM_THREADS") ? omp_get_max_threads() : 1;

    char pattern[] = "/tmp/sensors_XXXXXX";
    if (!mkdtemp(pattern)) fail("zacasne mape ni mogoce ustvariti");
    const fs::path work = pattern;
    const double start = MPI_Wtime();

    // 1. razbitje: branje iz baze v paketih (v svoji niti, da se paketi delijo sproti)
    Queue queue;
    std::thread producer;
    long exported_rows = 0;
    int readers = 0, batches = 0;
    double export_seconds = 0;
    bool export_ok = true;
    if (rank == 0) {
        const char* batch_env = std::getenv("SENSOR_BATCH_ROWS");
        const std::string batch_rows = batch_env ? batch_env : "50000";
        producer = std::thread([&, batch_rows] {
            const std::string command = "python3 /app/sensor_tasks.py export " + work.string() + " " + batch_rows;
            FILE* pipe = popen(command.c_str(), "r");
            if (!pipe) {
                export_ok = false;
                queue.close();
                return;
            }
            char buffer[4096];
            while (std::fgets(buffer, sizeof buffer, pipe)) {
                std::istringstream line(buffer);
                std::string kind;
                line >> kind;
                if (kind == "BATCH") {
                    std::string path;
                    line >> path;
                    queue.push({batches++, path});
                } else if (kind == "END") {
                    line >> exported_rows >> export_seconds >> readers;
                }
            }
            export_ok = pclose(pipe) == 0;
            queue.close();
        });
    }

    // 3. procesiranje: delni rezultati po napravah (OpenMP po napravah v paketu)
    Options options;
    options.label = "analiza senzorjev";
    options.payload_for = [](const Task& task) { return read_file(task.payload); };
    options.process = [threads](const std::string& payload) {
        Result result;
        const size_t rows = payload.size() / (7 * sizeof(double));
        std::vector<double> data(rows * 7);
        std::memcpy(data.data(), payload.data(), rows * 7 * sizeof(double));

        std::map<int, std::vector<const double*>> by_device;
        for (size_t i = 0; i < rows; ++i) {
            const double* row = &data[i * 7];
            if (std::isnan(row[2]) || std::isnan(row[3]) || std::isnan(row[4])) continue;
            by_device[static_cast<int>(row[0])].push_back(row);
        }
        std::vector<std::pair<int, std::vector<const double*>>> groups(by_device.begin(), by_device.end());
        for (auto& [device, list] : groups) {
            std::stable_sort(list.begin(), list.end(), [](const double* a, const double* b) { return a[1] < b[1]; });
        }
        std::vector<Part> parts(groups.size());
        #pragma omp parallel for num_threads(threads) schedule(dynamic)
        for (size_t g = 0; g < groups.size(); ++g) parts[g] = analyse(groups[g].first, groups[g].second);

        result.ok = true;
        result.body = serialize(parts);
        result.units = static_cast<long>(rows);
        return result;
    };

    // 4. zbiranje: delni rezultati vseh paketov po napravah
    std::map<int, std::vector<Part>> parts;
    options.collect = [&](const Task&, std::string&& body, int) { parse(body, parts); };
    options.describe = [](int tasks, long units) {
        return std::to_string(tasks) + " paketov -> " + std::to_string(units) + " meritev";
    };

    // 2. posiljanje in 3. procesiranje: vsak prebrani paket takoj dobi prost proces
    const double analysis_start = MPI_Wtime();
    const Summary summary = run(queue, options);

    if (rank == 0) {
        producer.join();
        const double analysis_seconds = MPI_Wtime() - analysis_start;
        if (!export_ok) fail("branje meritev iz MongoDB ni uspelo (sensor_tasks.py export)");
        if (exported_rows == 0) fail("v kolekciji mobileSensorReadings ni meritev");

        std::vector<std::pair<std::string, std::string>> devices;  // deviceId, userEmail
        std::istringstream device_lines(read_file(work / "devices.tsv"));
        std::string line;
        while (std::getline(device_lines, line)) {
            const size_t tab = line.find('\t');
            devices.emplace_back(line.substr(0, tab), tab == std::string::npos ? "" : line.substr(tab + 1));
        }

        // 5. prikaz: porocilo (JSON za aplikacijo) in povzetek v izpisu
        std::vector<Part> merged;
        for (auto& [device, list] : parts) merged.push_back(merge(list));
        std::sort(merged.begin(), merged.end(), [](const Part& a, const Part& b) { return a.n > b.n; });

        long readings = 0, falls = 0, shocks = 0;
        double distance = 0, still = 0, walk = 0, intense = 0;
        std::ostringstream json;
        json << "{\"type\": \"sensors\", \"devices\": [";
        for (size_t i = 0; i < merged.size(); ++i) {
            const Part& p = merged[i];
            const auto& [id, email] = p.device < static_cast<int>(devices.size())
                                          ? devices[p.device]
                                          : std::pair<std::string, std::string>{"?", "?"};
            const double mean = p.sum / p.n, sd = std::sqrt(std::max(0.0, p.sum2 / p.n - mean * mean));
            readings += p.n, falls += p.falls, shocks += p.shocks, distance += p.distance;
            still += p.still, walk += p.walk, intense += p.intense;
            json << (i ? ", " : "") << "{\"deviceId\": " << json_string(id) << ", \"userEmail\": " << json_string(email)
                 << ", \"readings\": " << p.n << ", \"from\": \"" << iso_time(p.t0) << "\", \"to\": \"" << iso_time(p.t1)
                 << "\", \"sessions\": " << p.sessions << ", \"meanG\": " << json_number(mean)
                 << ", \"stdG\": " << json_number(sd) << ", \"maxG\": " << json_number(p.max_g)
                 << ", \"activitySeconds\": {\"still\": " << json_number(p.still, 0) << ", \"walk\": "
                 << json_number(p.walk, 0) << ", \"intense\": " << json_number(p.intense, 0) << "}"
                 << ", \"pauses\": " << p.pauses << ", \"longestPauseSeconds\": " << json_number(p.longest_pause, 0)
                 << ", \"shocks\": " << p.shocks << ", \"falls\": " << p.falls
                 << ", \"distanceKm\": " << json_number(p.distance / 1000)
                 << ", \"avgSpeedKmh\": " << json_number(p.moving > 0 ? p.distance / p.moving * 3.6 : 0, 2)
                 << ", \"maxSpeedKmh\": " << json_number(p.max_speed * 3.6, 2) << ", \"fallEvents\": [";
            for (size_t e = 0; e < p.events.size(); ++e) {
                const Event& ev = p.events[e];
                json << (e ? ", " : "") << "{\"at\": \"" << iso_time(ev.t) << "\", \"latitude\": "
                     << json_number(ev.lat, 6) << ", \"longitude\": " << json_number(ev.lon, 6)
                     << ", \"peakG\": " << json_number(ev.peak, 2) << "}";
            }
            json << "]}";
        }
        json << "], \"totals\": {\"readings\": " << readings << ", \"devices\": " << merged.size()
             << ", \"distanceKm\": " << json_number(distance / 1000) << ", \"shocks\": " << shocks
             << ", \"falls\": " << falls << ", \"activitySeconds\": {\"still\": " << json_number(still, 0)
             << ", \"walk\": " << json_number(walk, 0) << ", \"intense\": " << json_number(intense, 0) << "}}"
             << ", \"processes\": " << size << ", \"threadsPerProcess\": " << threads << ", \"batches\": " << batches
             << ", \"readers\": " << readers << ", \"exportSeconds\": " << json_number(export_seconds, 2)
             << ", \"analysisSeconds\": " << json_number(analysis_seconds, 2)
             << ", \"totalSeconds\": " << json_number(MPI_Wtime() - start, 2)
             << ", \"sentMB\": " << json_number(summary.sent_mb, 2) << ", \"receivedMB\": "
             << json_number(summary.received_mb, 2) << ", \"ranks\": [";
        for (size_t i = 0; i < summary.rank_lines.size(); ++i) {
            json << (i ? ", " : "") << json_string(summary.rank_lines[i].substr(2));
        }
        json << "]}";
        const fs::path report = work / "report.json";
        write_file(report, json.str());
        const char* save = std::getenv("SENSORS_SAVE");  // compare.py: 0 = brez shranjevanja
        if (!(save && std::string(save) == "0") &&
            run_command("python3 /app/sensor_tasks.py save " + report.string()) != 0) {
            fail("shranjevanje porocila v MongoDB ni uspelo");
        }

        std::cout << "Procesov: " << size << " (niti na proces: " << threads << ")\n";
        for (const auto& rank_line : summary.rank_lines) std::cout << rank_line << "\n";
        std::cout << "Naprav: " << merged.size() << ", meritev: " << readings << ", paketov: " << batches
                  << "\nPrevozena razdalja [km]: " << fixed(distance / 1000, 2) << ", sunkov: " << shocks
                  << ", moznih padcev: " << falls
                  << "\nBranje iz baze [s]: " << fixed(export_seconds) << " (bralcev: " << readers << ")"
                  << "\nMed procesi poslano / prejeto [MB]: " << fixed(summary.sent_mb, 2) << " / "
                  << fixed(summary.received_mb, 2)
                  << "\nCas analize (z branjem) [s]: " << fixed(analysis_seconds)
                  << "\nSkupni cas [s]: " << fixed(MPI_Wtime() - start) << std::endl;
    }

    fs::remove_all(work);
    MPI_Finalize();
    return 0;
}
