// Porazdeljeni zajem planinskih poti s hribi.net: razbitje -> posiljanje -> procesiranje -> zbiranje -> prikaz.
// Rank 0 prebere regije (REGIONS v trail-scraper.js) in iz njih sestavi seznam gora. Gore so naloge,
// ki jih procesi dobivajo sproti (dispatch.hpp). Vsak proces stran gore in njenih poti prebere sam,
// zato mora imeti vsak racunalnik dostop do interneta. Poti se zberejo na ranku 0, ki jih shrani v MongoDB
// z obstojeco funkcijo upsertTrails().
#include "dispatch.hpp"

#include <atomic>
#include <map>
#include <set>

using namespace dispatch;

static const std::string SCRAPER = "node /hribovc/trail-scraper.js";

static int env_int(const char* name, int fallback) {
    const char* value = std::getenv(name);
    return value && std::atoi(value) > 0 ? std::atoi(value) : fallback;
}

static std::vector<std::string> split_tabs(const std::string& line) {
    std::vector<std::string> parts;
    std::stringstream stream(line);
    std::string part;
    while (std::getline(stream, part, '\t')) parts.push_back(part);
    return parts;
}

static long count_lines(const std::string& text) {
    long lines = 0;
    for (char c : text) lines += c == '\n';
    return lines;
}

int main(int argc, char** argv) {
    int provided = 0;
    MPI_Init_thread(&argc, &argv, MPI_THREAD_FUNNELED, &provided);
    int rank = 0, size = 1;
    MPI_Comm_rank(MPI_COMM_WORLD, &rank);
    MPI_Comm_size(MPI_COMM_WORLD, &size);

    char pattern[] = "/tmp/trails_XXXXXX";
    if (!mkdtemp(pattern)) fail("zacasne mape ni mogoce ustvariti");
    const fs::path work = pattern;
    const double start = MPI_Wtime();

    // 1. razbitje: regije -> seznam gora (naloge)
    Queue queue;
    std::map<std::string, int> mountains_per_region;
    if (rank == 0) {
        const int per_region = env_int("TRAILS_MOUNTAINS_PER_REGION", 10);
        const int per_mountain = env_int("TRAILS_PER_MOUNTAIN", 10);
        const fs::path list = work / "mountains.tsv";
        if (run_command(SCRAPER + " regions " + list.string() + " " + std::to_string(per_region)) != 0) {
            fail("seznama gora s hribi.net ni mogoce prebrati (ali ima ta racunalnik internet?)");
        }
        std::istringstream lines(read_file(list));
        std::string line;
        int id = 0;
        while (std::getline(lines, line)) {
            const auto parts = split_tabs(line);
            if (parts.size() != 2) continue;
            ++mountains_per_region[parts[0]];
            queue.push({id++, line + "\t" + std::to_string(per_mountain)});
        }
        queue.close();
        std::cout << "Regij: " << mountains_per_region.size() << ", gora: " << id
                  << " (najvec " << per_region << " na regijo, " << per_mountain << " poti na goro)" << std::endl;
    }

    // 3. procesiranje: ena gora = en klic obstojecega zajemalnika (trail-scraper.js)
    std::atomic<int> sequence{0};
    Options options;
    options.label = "zajem poti";
    options.process = [&](const std::string& payload) {
        const auto parts = split_tabs(payload);
        Result result;
        if (parts.size() != 3) {
            result.body = "neveljavna naloga";
            return result;
        }
        const fs::path out = work / ("gora" + std::to_string(sequence++) + ".jsonl");
        const int code = run_command(SCRAPER + " mountain " + quote(parts[0]) + " " + quote(parts[1]) + " " +
                                     out.string() + " " + parts[2]);
        if (code != 0) {
            result.body = code == 2 ? "hribi.net ni dosegljiv" : "napaka zajemalnika";
            return result;
        }
        result.ok = true;
        result.body = read_file(out);
        result.units = count_lines(result.body);
        fs::remove(out);
        return result;
    };

    // 4. zbiranje: poti vseh gora v eno datoteko
    std::string trails;
    std::map<std::string, long> trails_per_region;
    options.collect = [&](const Task& task, std::string&& body, int) {
        trails_per_region[split_tabs(task.payload)[0]] += count_lines(body);
        trails += body;
    };
    options.describe = [](int tasks, long units) {
        return std::to_string(tasks) + " gora -> " + std::to_string(units) + " poti";
    };

    // 2. posiljanje in 3. procesiranje tecejo hkrati: prosti proces dobi naslednjo goro
    const double scrape_start = MPI_Wtime();
    const Summary summary = run(queue, options);

    if (rank == 0) {
        const double scrape_seconds = MPI_Wtime() - scrape_start;
        const long total = count_lines(trails);
        write_file(work / "trails.jsonl", trails);

        std::ostringstream meta;
        int mountains = 0;
        for (const auto& [region, count] : mountains_per_region) mountains += count;
        meta << "{\"processes\": " << size << ", \"regions\": " << mountains_per_region.size()
             << ", \"mountains\": " << mountains << ", \"droppedMountains\": " << summary.dropped
             << ", \"scrapeSeconds\": " << fixed(scrape_seconds, 2) << ", \"ranks\": [";
        for (size_t i = 0; i < summary.rank_lines.size(); ++i) {
            meta << (i ? ", " : "") << json_string(summary.rank_lines[i].substr(2));
        }
        meta << "]}";
        write_file(work / "meta.json", meta.str());

        // 5. prikaz: shranjevanje v bazo in porocilo
        const char* save = std::getenv("TRAILS_SAVE");  // compare.py: 0 = brez shranjevanja
        if (total > 0 && !(save && std::string(save) == "0") && run_command(SCRAPER + " save " + (work / "trails.jsonl").string() + " " +
                                     (work / "meta.json").string()) != 0) {
            fail("shranjevanje poti v MongoDB ni uspelo");
        }
        std::cout << "Procesov: " << size << "\n";
        for (const auto& line : summary.rank_lines) std::cout << line << "\n";
        std::cout << "Poti po regijah:\n";
        for (const auto& [region, count] : mountains_per_region) {
            std::cout << "  " << region << ": " << count << " gora -> " << trails_per_region[region] << " poti\n";
        }
        if (summary.dropped) std::cout << "Opuscenih gora (3 neuspeli poskusi): " << summary.dropped << "\n";
        std::cout << "Zajetih poti: " << total
                  << "\nMed procesi poslano / prejeto [MB]: " << fixed(summary.sent_mb, 2) << " / "
                  << fixed(summary.received_mb, 2)
                  << "\nCas zajema [s]: " << fixed(scrape_seconds)
                  << "\nSkupni cas [s]: " << fixed(MPI_Wtime() - start) << std::endl;
    }

    fs::remove_all(work);
    MPI_Finalize();
    return 0;
}
