/**
 * 地图编辑器的 C++/WASM 几何入口，调用方为 geometry-worker.js。
 * 数据约定：坐标为编辑器地图坐标；length 是 double 元素数，不是字节数。
 * 输入指针在调用期间有效，需由调用方配对 alloc_f64/free_f64 管理。
 * 输出统一放在 result 中，通过 result_pointer/result_length 读取，下一次写结果即失效。
 * job/hexJob/fragmentJob 为模块内单例：同一 WASM 实例不能交错执行两个同类任务；
 * 并行来自多个 Worker 各自的实例，begin/run_batch/finish 负责单个任务的分批推进。
 * 阅读主流程：hex_resample_begin → run_batch → 可选 hex_partition_domains → finish。
 * Voronoi 与河流接口仍供相应的兼容／辅助流程使用，不是 Hex 主路径的必经步骤。
 */
#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <deque>
#include <iterator>
#include <limits>
#include <map>
#include <numeric>
#include <queue>
#include <set>
#include <unordered_map>
#include <vector>

#include <emscripten/emscripten.h>
#include <clipper2/clipper.h>
#include <clipper2/clipper.triangulation.h>

namespace {
struct Point { double x; double y; };
struct BucketKey {
    std::int32_t x;
    std::int32_t y;
    bool operator==(const BucketKey&) const = default;
};
struct BucketHash {
    std::size_t operator()(const BucketKey& key) const noexcept {
        return static_cast<std::uint32_t>(key.x) * 0x9e3779b1u
            ^ static_cast<std::uint32_t>(key.y);
    }
};
struct VoronoiJob {
    std::vector<Point> seeds;
    std::unordered_map<BucketKey, std::vector<std::size_t>, BucketHash> buckets;
    double areaX = 0, areaY = 0, width = 0, height = 0, bucketSize = 1;
    std::int32_t minBucketX = 0, minBucketY = 0, maxBucketX = 0, maxBucketY = 0;
    std::size_t next = 0;
    std::size_t end = 0;
};

struct FragmentFilterJob {
    Clipper2Lib::PathsD domains;
    Clipper2Lib::PathsD rivers;
    Clipper2Lib::PathsD candidates;
    Clipper2Lib::PathsD accepted;
    Clipper2Lib::PathD resolvedOrigins;
    double averageCellArea = 0;
    std::size_t problemCount = 0;
    std::size_t next = 0;
};

struct HexResampleSource {
    // owner 是逻辑归属，hardDomain 是不可自由跨越的约束域，两者不能混用。
    std::uint32_t owner = 0;
    std::uint32_t hardDomain = 0;
    Clipper2Lib::PathsD rings;
    double minX = 0, minY = 0, maxX = 0, maxY = 0;
};

struct HexResampleJob {
    // owners 按 column * rows + row 编号，-1 表示该格心未命中源域；
    // 它只是裁剪前的采样状态，最终碎片与邻接由 finishClippedHexGraph 构建。
    std::vector<HexResampleSource> sources;
    std::vector<Clipper2Lib::PathsD> hardDomains;
    std::vector<std::vector<std::uint32_t>> buckets;
    std::vector<std::int32_t> owners;
    std::vector<std::uint32_t> ownerDomains;
    std::vector<bool> discardableDomains;
    std::map<std::uint32_t, std::uint32_t> boundaryOnlyOwners;
    double x = 0, y = 0, width = 0, height = 0, radius = 1;
    double columnStep = 1, rowStep = 1;
    std::uint32_t columns = 0, rows = 0, bucketColumns = 0, bucketRows = 0;
    std::uint32_t ownerCount = 0;
    double shapeRandomness = 0;
    std::uint32_t shapeSeed = 1;
    std::size_t sampledCount = 0;
    std::size_t next = 0;
};

struct GraphSegment {
    Clipper2Lib::PointD a, b;
    std::vector<double> cuts {0.0, 1.0};
};

struct GraphNodeKey {
    std::int64_t x, y;
    bool operator<(const GraphNodeKey& other) const {
        return x != other.x ? x < other.x : y < other.y;
    }
};

VoronoiJob job;
FragmentFilterJob fragmentJob;
HexResampleJob hexJob;
std::vector<double> result;

/** 解码 [源数, (owner, hardDomain, 环数, (点数, x,y...))...]。
 * 输出源多边形及包围盒，ownerCount 为最大 owner + 1；false 表示无可用源或数据不足。
 * 环保持输入顺序，孔洞语义由后续偶奇填充判断，不在此处推断邻接。
 */
bool decodeOwnedPolygons(const double* values, std::size_t length,
    std::vector<HexResampleSource>& sources, std::uint32_t& ownerCount) {
    sources.clear(); ownerCount = 0;
    if (!values || !length) return false;
    std::size_t cursor = 0;
    const auto sourceCount = static_cast<std::size_t>(values[cursor++]);
    sources.reserve(sourceCount);
    for (std::size_t sourceIndex = 0; sourceIndex < sourceCount; ++sourceIndex) {
        if (cursor + 2 >= length) return false;
        HexResampleSource source;
        source.owner = static_cast<std::uint32_t>(values[cursor++]);
        source.hardDomain = static_cast<std::uint32_t>(values[cursor++]);
        ownerCount = std::max(ownerCount, source.owner + 1);
        const auto ringCount = static_cast<std::size_t>(values[cursor++]);
        source.minX = source.minY = std::numeric_limits<double>::infinity();
        source.maxX = source.maxY = -std::numeric_limits<double>::infinity();
        for (std::size_t ringIndex = 0; ringIndex < ringCount; ++ringIndex) {
            if (cursor >= length) return false;
            const auto pointCount = static_cast<std::size_t>(values[cursor++]);
            if (cursor + pointCount * 2 > length) return false;
            Clipper2Lib::PathD ring; ring.reserve(pointCount);
            for (std::size_t pointIndex = 0; pointIndex < pointCount; ++pointIndex) {
                const double x = values[cursor++], y = values[cursor++];
                ring.push_back({x, y});
                source.minX = std::min(source.minX, x); source.maxX = std::max(source.maxX, x);
                source.minY = std::min(source.minY, y); source.maxY = std::max(source.maxY, y);
            }
            if (ring.size() >= 3) source.rings.push_back(std::move(ring));
        }
        if (!source.rings.empty()) sources.push_back(std::move(source));
    }
    return !sources.empty() && ownerCount > 0;
}

// 闭合环输入：[路径数, (点数, x,y...)...]；不足三点的路径不进入结果。
Clipper2Lib::PathsD decodePaths(const double* values, std::size_t length) {
    Clipper2Lib::PathsD paths;
    if (!values || length == 0) return paths;
    std::size_t cursor = 0;
    const auto pathCount = static_cast<std::size_t>(values[cursor++]);
    paths.reserve(pathCount);
    for (std::size_t pathIndex = 0; pathIndex < pathCount && cursor < length; ++pathIndex) {
        const auto pointCount = static_cast<std::size_t>(values[cursor++]);
        Clipper2Lib::PathD path;
        path.reserve(pointCount);
        for (std::size_t pointIndex = 0; pointIndex < pointCount && cursor + 1 < length; ++pointIndex) {
            path.push_back({values[cursor], values[cursor + 1]});
            cursor += 2;
        }
        if (path.size() >= 3) paths.push_back(std::move(path));
    }
    return paths;
}

// 同一打包格式用于开放折线，最低两点；不要把河流折线当作闭合填充环。
Clipper2Lib::PathsD decodeOpenPaths(const double* values, std::size_t length) {
    Clipper2Lib::PathsD paths;
    if (!values || length == 0) return paths;
    std::size_t cursor = 0;
    const auto pathCount = static_cast<std::size_t>(values[cursor++]);
    paths.reserve(pathCount);
    for (std::size_t pathIndex = 0; pathIndex < pathCount && cursor < length; ++pathIndex) {
        const auto pointCount = static_cast<std::size_t>(values[cursor++]);
        Clipper2Lib::PathD path;
        path.reserve(pointCount);
        for (std::size_t pointIndex = 0; pointIndex < pointCount && cursor + 1 < length; ++pointIndex) {
            path.push_back({values[cursor], values[cursor + 1]});
            cursor += 2;
        }
        if (path.size() >= 2) paths.push_back(std::move(path));
    }
    return paths;
}

// 将开放线裁到偶奇填充域内，保留开放输出；失败或空输入返回空路径集。
Clipper2Lib::PathsD clipOpenPathsToDomain(
    const Clipper2Lib::PathsD& paths, const Clipper2Lib::PathsD& domains) {
    if (paths.empty() || domains.empty()) return {};
    Clipper2Lib::ClipperD clipper(4);
    clipper.AddOpenSubject(paths);
    clipper.AddClip(domains);
    Clipper2Lib::PathsD closed, open;
    if (!clipper.Execute(Clipper2Lib::ClipType::Intersection,
        Clipper2Lib::FillRule::EvenOdd, closed, open)) return {};
    return open;
}

double squaredDistance(const Clipper2Lib::PointD& first, const Clipper2Lib::PointD& second) {
    const double dx = first.x - second.x, dy = first.y - second.y;
    return dx * dx + dy * dy;
}

double cross(const Clipper2Lib::PointD& a, const Clipper2Lib::PointD& b,
    const Clipper2Lib::PointD& c) {
    return (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
}

// 求非平行线段交点的参数 firstT/secondT；含端点容差，不处理共线重叠。
bool segmentIntersection(const GraphSegment& first, const GraphSegment& second,
    double& firstT, double& secondT) {
    constexpr double boundsEpsilon = 1e-9;
    if (std::max(first.a.x, first.b.x) + boundsEpsilon < std::min(second.a.x, second.b.x) ||
        std::max(second.a.x, second.b.x) + boundsEpsilon < std::min(first.a.x, first.b.x) ||
        std::max(first.a.y, first.b.y) + boundsEpsilon < std::min(second.a.y, second.b.y) ||
        std::max(second.a.y, second.b.y) + boundsEpsilon < std::min(first.a.y, first.b.y))
        return false;
    const double rx = first.b.x - first.a.x, ry = first.b.y - first.a.y;
    const double sx = second.b.x - second.a.x, sy = second.b.y - second.a.y;
    const double denominator = rx * sy - ry * sx;
    if (std::abs(denominator) < 1e-10) return false;
    const double qx = second.a.x - first.a.x, qy = second.a.y - first.a.y;
    firstT = (qx * sy - qy * sx) / denominator;
    secondT = (qx * ry - qy * rx) / denominator;
    constexpr double epsilon = 1e-9;
    return firstT >= -epsilon && firstT <= 1 + epsilon &&
        secondT >= -epsilon && secondT <= 1 + epsilon;
}

// 对各环做奇偶翻转，统一处理外环与孔洞；仅做归属采样，不生成图边。
bool pointInEvenOddDomain(const Clipper2Lib::PointD& point,
    const Clipper2Lib::PathsD& rings) {
    bool inside = false;
    for (const auto& ring : rings) {
        bool ringInside = false;
        for (std::size_t index = 0, previous = ring.size() - 1; index < ring.size(); previous = index++) {
            const auto& a = ring[index]; const auto& b = ring[previous];
            if ((a.y > point.y) != (b.y > point.y) &&
                point.x < (b.x - a.x) * (point.y - a.y) / (b.y - a.y) + a.x)
                ringInside = !ringInside;
        }
        if (ringInside) inside = !inside;
    }
    return inside;
}

// result 格式：[面数, (环数=1, 点数, x,y...)...]，供河流闭合面流程消费。
void encodeClosedFaces(const Clipper2Lib::PathsD& faces) {
    result.clear();
    result.push_back(static_cast<double>(faces.size()));
    for (const auto& face : faces) {
        result.push_back(1);
        result.push_back(static_cast<double>(face.size()));
        for (const auto& point : face) { result.push_back(point.x); result.push_back(point.y); }
    }
}

Clipper2Lib::PointD nearestPointOnSegment(const Clipper2Lib::PointD& point,
    const Clipper2Lib::PointD& start, const Clipper2Lib::PointD& end) {
    const double dx = end.x - start.x, dy = end.y - start.y;
    const double lengthSquared = dx * dx + dy * dy;
    if (lengthSquared <= 1e-18) return start;
    const double ratio = std::clamp(
        ((point.x - start.x) * dx + (point.y - start.y) * dy) / lengthSquared, 0.0, 1.0);
    return {start.x + dx * ratio, start.y + dy * ratio};
}

struct EndpointRef { std::size_t path; bool first; };

// result 格式：[路径数, 原始路径数, (点数, x,y...)...]；后者用来区分新增连接线。
void encodeOpenPaths(const Clipper2Lib::PathsD& paths, std::size_t originalCount) {
    result.clear();
    result.push_back(static_cast<double>(paths.size()));
    result.push_back(static_cast<double>(originalCount));
    for (const auto& path : paths) {
        result.push_back(static_cast<double>(path.size()));
        for (const auto& point : path) { result.push_back(point.x); result.push_back(point.y); }
    }
}

// 展开 PolyTree：每个非孔节点成为一个 polygon，其直接孔子节点作为内环；
// 递归继续收集孔中的岛，避免把多个分离组件误写成一个 polygon。
void collectPolygons(const Clipper2Lib::PolyPathD& parent,
    std::vector<std::vector<Clipper2Lib::PathD>>& polygons) {
    for (std::size_t index = 0; index < parent.Count(); ++index) {
        const Clipper2Lib::PolyPathD* node = parent.Child(index);
        if (!node->IsHole() && !node->Polygon().empty()) {
            std::vector<Clipper2Lib::PathD> polygon {node->Polygon()};
            for (std::size_t childIndex = 0; childIndex < node->Count(); ++childIndex) {
                const Clipper2Lib::PolyPathD* child = node->Child(childIndex);
                if (child->IsHole() && !child->Polygon().empty()) polygon.push_back(child->Polygon());
            }
            polygons.push_back(std::move(polygon));
        }
        collectPolygons(*node, polygons);
    }
}

void encodePolyTree(const Clipper2Lib::PolyTreeD& tree) {
    std::vector<std::vector<Clipper2Lib::PathD>> polygons;
    collectPolygons(tree, polygons);
    result.clear();
    result.push_back(static_cast<double>(polygons.size()));
    for (const auto& polygon : polygons) {
        result.push_back(static_cast<double>(polygon.size()));
        for (const auto& ring : polygon) {
            result.push_back(static_cast<double>(ring.size()));
            for (const auto& point : ring) {
                result.push_back(point.x);
                result.push_back(point.y);
            }
        }
    }
}

// 向 result 追加 [多边形数, (环数, (点数, x,y...))...]，不清空之前记录。
void appendPolygons(const std::vector<std::vector<Clipper2Lib::PathD>>& polygons) {
    result.push_back(static_cast<double>(polygons.size()));
    for (const auto& polygon : polygons) {
        result.push_back(static_cast<double>(polygon.size()));
        for (const auto& ring : polygon) {
            result.push_back(static_cast<double>(ring.size()));
            for (const auto& point : ring) { result.push_back(point.x); result.push_back(point.y); }
        }
    }
}

// 半平面裁剪：保留 normalX*x + normalY*y <= constant，用于 Voronoi 垂直平分线。
std::vector<Point> clipPolygon(
    const std::vector<Point>& polygon, double normalX, double normalY, double constant) {
    std::vector<Point> output;
    output.reserve(polygon.size() + 1);
    for (std::size_t index = 0; index < polygon.size(); ++index) {
        const Point& current = polygon[index];
        const Point& previous = polygon[(index + polygon.size() - 1) % polygon.size()];
        const double currentDistance = current.x * normalX + current.y * normalY - constant;
        const double previousDistance = previous.x * normalX + previous.y * normalY - constant;
        const bool currentInside = currentDistance <= 0;
        const bool previousInside = previousDistance <= 0;
        if (currentInside != previousInside) {
            const double ratio = previousDistance / (previousDistance - currentDistance);
            output.push_back({
                previous.x + (current.x - previous.x) * ratio,
                previous.y + (current.y - previous.y) * ratio,
            });
        }
        if (currentInside) output.push_back(current);
    }
    return output;
}

struct VoronoiCellResult {
    std::vector<Point> polygon;
    struct NeighborEdge { std::size_t index; Point first; Point second; };
    std::vector<NeighborEdge> neighbors;
};

// 用全部 seed 定义计算单个 cell；空间桶只做搜索剪枝，输出原 seed 索引的邻居。
VoronoiCellResult buildCell(std::size_t seedIndex) {
    const Point seed = job.seeds[seedIndex];
    std::vector<Point> polygon = {
        {job.areaX, job.areaY}, {job.areaX + job.width, job.areaY},
        {job.areaX + job.width, job.areaY + job.height}, {job.areaX, job.areaY + job.height},
    };
    const auto centerX = static_cast<std::int32_t>(std::floor((seed.x - job.areaX) / job.bucketSize));
    const auto centerY = static_cast<std::int32_t>(std::floor((seed.y - job.areaY) / job.bucketSize));
    std::vector<std::size_t> candidates;
    const auto visit = [&](std::int32_t bucketX, std::int32_t bucketY) {
        const auto found = job.buckets.find({bucketX, bucketY});
        if (found == job.buckets.end()) return;
        for (const std::size_t otherIndex : found->second) {
            if (otherIndex == seedIndex) continue;
            candidates.push_back(otherIndex);
            const Point other = job.seeds[otherIndex];
            const double normalX = other.x - seed.x;
            const double normalY = other.y - seed.y;
            const double constant = (other.x * other.x + other.y * other.y
                - seed.x * seed.x - seed.y * seed.y) / 2;
            polygon = clipPolygon(polygon, normalX, normalY, constant);
            if (polygon.empty()) break;
        }
    };

    for (std::int32_t ring = 0; !polygon.empty(); ++ring) {
        if (ring == 0) visit(centerX, centerY);
        else {
            for (std::int32_t x = centerX - ring; x <= centerX + ring && !polygon.empty(); ++x) {
                visit(x, centerY - ring);
                if (centerY + ring != centerY - ring) visit(x, centerY + ring);
            }
            for (std::int32_t y = centerY - ring + 1; y < centerY + ring && !polygon.empty(); ++y) {
                visit(centerX - ring, y);
                if (centerX + ring != centerX - ring) visit(centerX + ring, y);
            }
        }
        if (polygon.empty()) break;
        double radiusSquared = 0;
        for (const Point point : polygon) {
            const double x = point.x - seed.x, y = point.y - seed.y;
            radiusSquared = std::max(radiusSquared, x * x + y * y);
        }
        double nearest = std::numeric_limits<double>::infinity();
        if (centerX - ring > job.minBucketX)
            nearest = std::min(nearest, seed.x - (job.areaX + (centerX - ring) * job.bucketSize));
        if (centerX + ring < job.maxBucketX)
            nearest = std::min(nearest, job.areaX + (centerX + ring + 1) * job.bucketSize - seed.x);
        if (centerY - ring > job.minBucketY)
            nearest = std::min(nearest, seed.y - (job.areaY + (centerY - ring) * job.bucketSize));
        if (centerY + ring < job.maxBucketY)
            nearest = std::min(nearest, job.areaY + (centerY + ring + 1) * job.bucketSize - seed.y);
        if (!std::isfinite(nearest) || nearest * nearest > radiusSquared * 4 * (1 + 1e-12) + 1e-9)
            break;
    }
    std::vector<VoronoiCellResult::NeighborEdge> neighbors;
    for (const std::size_t otherIndex : candidates) {
        const Point other = job.seeds[otherIndex];
        const double normalX = other.x - seed.x, normalY = other.y - seed.y;
        const double constant = (other.x * other.x + other.y * other.y
            - seed.x * seed.x - seed.y * seed.y) / 2;
        const double scale = std::max({1.0, std::abs(constant),
            std::abs(normalX) * (std::abs(seed.x) + job.width),
            std::abs(normalY) * (std::abs(seed.y) + job.height)});
        const double tolerance = scale * 1e-8;
        bool sharesEdge = false;
        Point sharedFirst{}, sharedSecond{};
        for (std::size_t edge = 0; edge < polygon.size(); ++edge) {
            const Point& first = polygon[edge];
            const Point& second = polygon[(edge + 1) % polygon.size()];
            if (std::hypot(second.x - first.x, second.y - first.y) <= 1e-10) continue;
            const double firstResidual = std::abs(first.x * normalX + first.y * normalY - constant);
            const double secondResidual = std::abs(second.x * normalX + second.y * normalY - constant);
            if (firstResidual <= tolerance && secondResidual <= tolerance) {
                sharesEdge = true;
                sharedFirst = first;
                sharedSecond = second;
                break;
            }
        }
        if (sharesEdge) neighbors.push_back({otherIndex, sharedFirst, sharedSecond});
    }
    std::sort(neighbors.begin(), neighbors.end(), [](const auto& first, const auto& second) {
        return first.index < second.index;
    });
    neighbors.erase(std::unique(neighbors.begin(), neighbors.end(),
        [](const auto& first, const auto& second) { return first.index == second.index; }),
        neighbors.end());
    return {std::move(polygon), std::move(neighbors)};
}
#include "hex-domain-graph.h"
#include "hex-compact-partition.h"
#include "hex-partition-graph.h"
} // namespace

extern "C" {
EMSCRIPTEN_KEEPALIVE int hex_partition_graph(const double* values, std::size_t length) {
    return partitionHexGraph(values,length);
}
// 分配 length 个 double，返回 WASM 线性内存地址；释放时传原指针，不传 result_pointer。
EMSCRIPTEN_KEEPALIVE double* alloc_f64(std::size_t length) {
    return static_cast<double*>(std::malloc(length * sizeof(double)));
}
EMSCRIPTEN_KEEPALIVE void free_f64(double* pointer) { std::free(pointer); }

/** 初始化全部 Voronoi seed 和搜索桶。packedSeeds 为 seedCount 对 x/y。
 * 矩形限定输出域，bucketSize 只影响搜索；返回 1 成功，0 输入无效。
 */
EMSCRIPTEN_KEEPALIVE int voronoi_begin(
    const double* packedSeeds, std::size_t seedCount, double areaX, double areaY,
    double width, double height, double bucketSize) {
    if (!packedSeeds || seedCount == 0 || bucketSize <= 0) return 0;
    job = {};
    job.areaX = areaX; job.areaY = areaY; job.width = width;
    job.height = height; job.bucketSize = bucketSize;
    job.minBucketX = job.minBucketY = std::numeric_limits<std::int32_t>::max();
    job.maxBucketX = job.maxBucketY = std::numeric_limits<std::int32_t>::min();
    job.seeds.reserve(seedCount);
    for (std::size_t index = 0; index < seedCount; ++index) {
        const Point seed {packedSeeds[index * 2], packedSeeds[index * 2 + 1]};
        job.seeds.push_back(seed);
        const auto x = static_cast<std::int32_t>(std::floor((seed.x - areaX) / bucketSize));
        const auto y = static_cast<std::int32_t>(std::floor((seed.y - areaY) / bucketSize));
        job.buckets[{x, y}].push_back(index);
        job.minBucketX = std::min(job.minBucketX, x); job.minBucketY = std::min(job.minBucketY, y);
        job.maxBucketX = std::max(job.maxBucketX, x); job.maxBucketY = std::max(job.maxBucketY, y);
    }
    job.end = seedCount;
    return 1;
}

// 分段输出 [startIndex,endIndex)，仍使用完整 seed 集求 cell，保证跨 Worker 分段一致。
EMSCRIPTEN_KEEPALIVE int voronoi_begin_range(
    const double* packedSeeds, std::size_t seedCount, double areaX, double areaY,
    double width, double height, double bucketSize,
    std::size_t startIndex, std::size_t endIndex) {
    if (!voronoi_begin(packedSeeds, seedCount, areaX, areaY,
        width, height, bucketSize)) return 0;
    job.next = std::min(startIndex, seedCount);
    job.end = std::max(job.next, std::min(endIndex, seedCount));
    return 1;
}

// 最多生成 maxCells 个 cell（至少一个），返回累计游标，不是本批数量。
// result：[本批数, (点数, x/y..., 邻居数, (seed索引, 边起点x/y, 终点x/y)...)...]。
EMSCRIPTEN_KEEPALIVE std::size_t voronoi_run_batch(std::size_t maxCells) {
    const std::size_t end = std::min(job.next + std::max<std::size_t>(maxCells, 1), job.end);
    result.clear();
    result.push_back(static_cast<double>(end - job.next));
    for (std::size_t index = job.next; index < end; ++index) {
        const VoronoiCellResult cell = buildCell(index);
        result.push_back(static_cast<double>(cell.polygon.size()));
        for (const Point point : cell.polygon) { result.push_back(point.x); result.push_back(point.y); }
        result.push_back(static_cast<double>(cell.neighbors.size()));
        for (const auto& neighbor : cell.neighbors) {
            result.push_back(static_cast<double>(neighbor.index));
            result.push_back(neighbor.first.x); result.push_back(neighbor.first.y);
            result.push_back(neighbor.second.x); result.push_back(neighbor.second.y);
        }
    }
    job.next = end;
    return end;
}
// range 模式下是结束索引，不是 end-start；调用方与 run_batch 返回游标比较。
EMSCRIPTEN_KEEPALIVE std::size_t voronoi_total() { return job.end; }
// 共享结果缓冲区视图；JS 需在下一次调用或内存增长前复制／重新取得视图。
EMSCRIPTEN_KEEPALIVE const double* result_pointer() { return result.data(); }
EMSCRIPTEN_KEEPALIVE std::size_t result_length() { return result.size(); }
EMSCRIPTEN_KEEPALIVE void voronoi_finish() { job = {}; result.clear(); }

/** 多边形布尔运算，输入为 decodePaths 格式，成功后 result 为 PolyTree 多多边形编码。
 * operation：0交/1并/2差使用4位精度；3并/4交/5差使用6位精度。
 * 仅 operation=3 使用 NonZero，其余使用 EvenOdd。返回 1 成功，0 失败。
 */
EMSCRIPTEN_KEEPALIVE int polygon_boolean(
    const double* subjectValues, std::size_t subjectLength,
    const double* clipValues, std::size_t clipLength, int operation) {
    const Clipper2Lib::PathsD subjects = decodePaths(subjectValues, subjectLength);
    const Clipper2Lib::PathsD clips = decodePaths(clipValues, clipLength);
    Clipper2Lib::ClipType clipType;
    switch (operation) {
        case 0: case 4: clipType = Clipper2Lib::ClipType::Intersection; break;
        case 1: case 3: clipType = Clipper2Lib::ClipType::Union; break;
        case 2: case 5: clipType = Clipper2Lib::ClipType::Difference; break;
        default: return 0;
    }
    Clipper2Lib::ClipperD clipper(operation >= 3 ? 6 : 4);
    clipper.AddSubject(subjects);
    if (!clips.empty()) clipper.AddClip(clips);
    Clipper2Lib::PolyTreeD tree;
    if (!clipper.Execute(clipType, operation == 3 ? Clipper2Lib::FillRule::NonZero :
        Clipper2Lib::FillRule::EvenOdd, tree)) return 0;
    encodePolyTree(tree);
    return 1;
}

/** 渲染网格生成：输入 [地块数, (环数, (点数,x/y...))...]。
 * 输出 [地块数, (三角形数, 每个三角形6个坐标)...]；不改归属与拓扑。
 * 返回 1 成功；0 失败，其中三角化失败另写 [-1, 地块索引, Clipper状态]。
 */
EMSCRIPTEN_KEEPALIVE int triangulate_areas(
    const double* values, std::size_t length) {
    if (!values || length == 0) return 0;
    std::size_t cursor = 0;
    const auto areaCount = static_cast<std::size_t>(values[cursor++]);
    result.clear();
    result.push_back(static_cast<double>(areaCount));
    for (std::size_t area = 0; area < areaCount; ++area) {
        if (cursor >= length) return 0;
        const auto pathCount = static_cast<std::size_t>(values[cursor++]);
        Clipper2Lib::PathsD paths;
        paths.reserve(pathCount);
        for (std::size_t path = 0; path < pathCount; ++path) {
            if (cursor >= length) return 0;
            const auto pointCount = static_cast<std::size_t>(values[cursor++]);
            Clipper2Lib::PathD ring;
            ring.reserve(pointCount);
            for (std::size_t point = 0; point < pointCount; ++point) {
                if (cursor + 1 >= length) return 0;
                ring.push_back({values[cursor], values[cursor + 1]});
                cursor += 2;
            }
            if (ring.size() >= 3) paths.push_back(std::move(ring));
        }
        // Normalize the same even-odd fill as the display polygons. Touching
        // rings and inconsistent hole winding are not valid triangulator input.
        // This only builds the render mesh; Hex ownership/adjacency is unchanged.
        Clipper2Lib::ClipperD normalizer(6);
        normalizer.AddSubject(paths);
        Clipper2Lib::PolyTreeD tree;
        if (!normalizer.Execute(Clipper2Lib::ClipType::Union,
            Clipper2Lib::FillRule::EvenOdd, tree)) return 0;
        const auto normalized = Clipper2Lib::PolyTreeToPathsD(tree);
        Clipper2Lib::PathsD triangles;
        auto status = Clipper2Lib::Triangulate(normalized, 6, triangles, true);
        // Optional Delaunay improvement may fail on extremely thin triangles.
        if (status != Clipper2Lib::TriangulateResult::success) {
            triangles.clear();
            status = Clipper2Lib::Triangulate(normalized, 6, triangles, false);
        }
        if (status != Clipper2Lib::TriangulateResult::success || triangles.empty()) {
            result = {-1, static_cast<double>(area), static_cast<double>(status)};
            return 0;
        }
        result.push_back(static_cast<double>(triangles.size()));
        for (const auto& triangle : triangles) {
            if (triangle.size() != 3) return 0;
            for (const auto& point : triangle) {
                result.push_back(point.x);
                result.push_back(point.y);
            }
        }
    }
    return cursor == length;
}

/** 在域内为河流开放端点生成连接候选，目标可来自其他河流或辅助线。
 * 三组路径分别使用闭合域／开放线编码；容差和最大连接长度均为地图坐标单位。
 * 返回 1 成功、0 输入无效；输出使用 encodeOpenPaths，候选仍需后续筛选。
 */
EMSCRIPTEN_KEEPALIVE int river_connection_candidates(
    const double* domainValues, std::size_t domainLength,
    const double* riverValues, std::size_t riverLength,
    const double* targetValues, std::size_t targetLength,
    double snapTolerance, double maxConnectionLength) {
    const Clipper2Lib::PathsD domains = decodePaths(domainValues, domainLength);
    Clipper2Lib::PathsD rivers = clipOpenPathsToDomain(
        decodeOpenPaths(riverValues, riverLength), domains);
    const Clipper2Lib::PathsD targets = clipOpenPathsToDomain(
        decodeOpenPaths(targetValues, targetLength), domains);
    if (domains.empty() || snapTolerance < 0 || maxConnectionLength < 0)
        return 0;
    if (rivers.empty()) {
        encodeOpenPaths({}, 0);
        return 1;
    }
    const double snapSquared = snapTolerance * snapTolerance;
    const auto nearestOnPaths = [](const Clipper2Lib::PointD& point,
        const Clipper2Lib::PathsD& paths, std::size_t excludedPath,
        bool closePaths, Clipper2Lib::PointD& nearest, double& bestSquared) {
        for (std::size_t pathIndex = 0; pathIndex < paths.size(); ++pathIndex) {
            if (pathIndex == excludedPath) continue;
            const auto& path = paths[pathIndex];
            const std::size_t segmentCount = closePaths ? path.size() : path.size() - 1;
            for (std::size_t index = 0; index < segmentCount; ++index) {
                const auto candidate = nearestPointOnSegment(
                    point, path[index], path[(index + 1) % path.size()]);
                const double distance = squaredDistance(point, candidate);
                if (distance < bestSquared) { bestSquared = distance; nearest = candidate; }
            }
        }
    };

    for (std::size_t pathIndex = 0; pathIndex < rivers.size(); ++pathIndex) {
        for (const bool first : {true, false}) {
            auto& endpoint = first ? rivers[pathIndex].front() : rivers[pathIndex].back();
            Clipper2Lib::PointD nearest = endpoint;
            double bestSquared = snapSquared + 1e-12;
            nearestOnPaths(endpoint, domains, std::numeric_limits<std::size_t>::max(),
                true, nearest, bestSquared);
            nearestOnPaths(endpoint, rivers, pathIndex, false, nearest, bestSquared);
            nearestOnPaths(endpoint, targets, std::numeric_limits<std::size_t>::max(),
                false, nearest, bestSquared);
            if (bestSquared <= snapSquared) endpoint = nearest;
        }
    }

    std::vector<std::size_t> riverParent(rivers.size());
    std::iota(riverParent.begin(), riverParent.end(), 0);
    const auto findRoot = [&](std::size_t value) {
        while (riverParent[value] != value) {
            riverParent[value] = riverParent[riverParent[value]];
            value = riverParent[value];
        }
        return value;
    };
    const auto unite = [&](std::size_t first, std::size_t second) {
        first = findRoot(first); second = findRoot(second);
        if (first != second) riverParent[second] = first;
    };
    const double connectedSquared = 1e-12;
    for (std::size_t first = 0; first < rivers.size(); ++first)
        for (std::size_t second = first + 1; second < rivers.size(); ++second) {
            bool connected = false;
            for (const auto& endpoint : {rivers[first].front(), rivers[first].back()}) {
                Clipper2Lib::PointD nearest = endpoint;
                double distance = connectedSquared + 1e-12;
                Clipper2Lib::PathsD candidate {rivers[second]};
                nearestOnPaths(endpoint, candidate, std::numeric_limits<std::size_t>::max(),
                    false, nearest, distance);
                if (distance <= connectedSquared) { connected = true; break; }
            }
            if (!connected)
                for (const auto& endpoint : {rivers[second].front(), rivers[second].back()}) {
                    Clipper2Lib::PointD nearest = endpoint;
                    double distance = connectedSquared + 1e-12;
                    Clipper2Lib::PathsD candidate {rivers[first]};
                    nearestOnPaths(endpoint, candidate, std::numeric_limits<std::size_t>::max(),
                        false, nearest, distance);
                    if (distance <= connectedSquared) { connected = true; break; }
                }
            if (connected) unite(first, second);
        }

    std::vector<EndpointRef> dangling;
    for (std::size_t pathIndex = 0; pathIndex < rivers.size(); ++pathIndex) {
        for (const bool first : {true, false}) {
            const auto& endpoint = first ? rivers[pathIndex].front() : rivers[pathIndex].back();
            Clipper2Lib::PointD nearest = endpoint;
            double bestSquared = std::numeric_limits<double>::infinity();
            nearestOnPaths(endpoint, domains, std::numeric_limits<std::size_t>::max(),
                true, nearest, bestSquared);
            nearestOnPaths(endpoint, rivers, pathIndex, false, nearest, bestSquared);
            nearestOnPaths(endpoint, targets, std::numeric_limits<std::size_t>::max(),
                false, nearest, bestSquared);
            if (bestSquared > connectedSquared) dangling.push_back({pathIndex, first});
        }
    }

    const std::size_t originalCount = rivers.size();
    const double maximumSquared = maxConnectionLength * maxConnectionLength;
    const auto appendConnector = [&](const Clipper2Lib::PointD& start,
        const Clipper2Lib::PointD& requestedEnd) {
        Clipper2Lib::PointD end = requestedEnd;
        GraphSegment connector {start, requestedEnd};
        double firstIntersection = 1.0;
        const auto inspectPaths = [&](const Clipper2Lib::PathsD& paths, bool closed) {
            for (const auto& path : paths) {
                const std::size_t segmentCount = closed ? path.size() : path.size() - 1;
                for (std::size_t index = 0; index < segmentCount; ++index) {
                    GraphSegment obstacle {path[index], path[(index + 1) % path.size()]};
                    double connectorT = 0, obstacleT = 0;
                    if (!segmentIntersection(connector, obstacle, connectorT, obstacleT)) continue;
                    if (connectorT > 1e-7 && connectorT < firstIntersection - 1e-9)
                        firstIntersection = connectorT;
                }
            }
        };
        inspectPaths(domains, true);
        Clipper2Lib::PathsD originalRivers(rivers.begin(), rivers.begin() + originalCount);
        inspectPaths(originalRivers, false);
        inspectPaths(targets, false);
        if (firstIntersection < 1.0) {
            end = {
                start.x + (requestedEnd.x - start.x) * firstIntersection,
                start.y + (requestedEnd.y - start.y) * firstIntersection,
            };
        }
        if (squaredDistance(start, end) <= 1e-12) return false;
        constexpr double duplicateToleranceSquared = 1e-10;
        for (std::size_t index = originalCount; index < rivers.size(); ++index) {
            const auto& existing = rivers[index];
            if (existing.size() != 2) continue;
            const bool sameDirection = squaredDistance(start, existing.front()) <= duplicateToleranceSquared &&
                squaredDistance(end, existing.back()) <= duplicateToleranceSquared;
            const bool reverseDirection = squaredDistance(start, existing.back()) <= duplicateToleranceSquared &&
                squaredDistance(end, existing.front()) <= duplicateToleranceSquared;
            if (sameDirection || reverseDirection) return false;
        }
        rivers.push_back({start, end});
        return true;
    };
    struct ConnectionOption {
        Clipper2Lib::PointD point;
        double distance;
    };
    constexpr std::size_t maximumOptionsPerEndpoint = 6;
    for (std::size_t firstIndex = 0; firstIndex < dangling.size(); ++firstIndex) {
        const auto firstRef = dangling[firstIndex];
        const auto firstPoint = firstRef.first
            ? rivers[firstRef.path].front() : rivers[firstRef.path].back();
        std::vector<ConnectionOption> options;
        const auto addOption = [&](const Clipper2Lib::PointD& point, double distance) {
            if (distance <= connectedSquared || distance > maximumSquared) return;
            for (const auto& option : options)
                if (squaredDistance(option.point, point) <= 1e-10) return;
            options.push_back({point, distance});
        };
        for (std::size_t secondIndex = 0; secondIndex < dangling.size(); ++secondIndex) {
            if (secondIndex == firstIndex ||
                findRoot(dangling[secondIndex].path) == findRoot(firstRef.path)) continue;
            const auto secondRef = dangling[secondIndex];
            const auto secondPoint = secondRef.first
                ? rivers[secondRef.path].front() : rivers[secondRef.path].back();
            addOption(secondPoint, squaredDistance(firstPoint, secondPoint));
        }
        const auto addNearestOnEachPath = [&](const Clipper2Lib::PathsD& paths, bool closed) {
            for (const auto& path : paths) {
                Clipper2Lib::PointD nearest = firstPoint;
                double distance = maximumSquared + 1e-12;
                Clipper2Lib::PathsD candidate {path};
                nearestOnPaths(firstPoint, candidate, std::numeric_limits<std::size_t>::max(),
                    closed, nearest, distance);
                addOption(nearest, distance);
            }
        };
        addNearestOnEachPath(domains, true);
        addNearestOnEachPath(targets, false);
        for (std::size_t pathIndex = 0; pathIndex < originalCount; ++pathIndex) {
            if (findRoot(pathIndex) == findRoot(firstRef.path)) continue;
            Clipper2Lib::PointD nearest = firstPoint;
            double distance = maximumSquared + 1e-12;
            Clipper2Lib::PathsD candidate {rivers[pathIndex]};
            nearestOnPaths(firstPoint, candidate, std::numeric_limits<std::size_t>::max(), false,
                nearest, distance);
            addOption(nearest, distance);
        }
        std::sort(options.begin(), options.end(), [](const auto& first, const auto& second) {
            return first.distance < second.distance;
        });
        std::size_t added = 0;
        for (const auto& option : options) {
            if (appendConnector(firstPoint, option.point) &&
                ++added >= maximumOptionsPerEndpoint) break;
        }
    }
    encodeOpenPaths(rivers, originalCount);
    return 1;
}

// 将域边与河流折线交点打断，再遍历平面图闭合面；用于辅助约束，不是 Hex 邻接判定。
// 输入闭合域/开放线，返回 1 并输出闭合面编码，空域返回 0。
EMSCRIPTEN_KEEPALIVE int river_constraint_faces(
    const double* domainValues, std::size_t domainLength,
    const double* riverValues, std::size_t riverLength) {
    const Clipper2Lib::PathsD domains = decodePaths(domainValues, domainLength);
    const Clipper2Lib::PathsD rivers = decodeOpenPaths(riverValues, riverLength);
    if (domains.empty()) return 0;

    std::vector<GraphSegment> segments;
    for (const auto& ring : domains)
        for (std::size_t index = 0; index < ring.size(); ++index)
            if (squaredDistance(ring[index], ring[(index + 1) % ring.size()]) > 1e-16)
                segments.push_back({ring[index], ring[(index + 1) % ring.size()]});
    for (const auto& path : rivers)
        for (std::size_t index = 1; index < path.size(); ++index)
            if (squaredDistance(path[index - 1], path[index]) > 1e-16)
                segments.push_back({path[index - 1], path[index]});

    for (std::size_t first = 0; first < segments.size(); ++first)
        for (std::size_t second = first + 1; second < segments.size(); ++second) {
            double firstT = 0, secondT = 0;
            if (!segmentIntersection(segments[first], segments[second], firstT, secondT)) continue;
            segments[first].cuts.push_back(std::clamp(firstT, 0.0, 1.0));
            segments[second].cuts.push_back(std::clamp(secondT, 0.0, 1.0));
        }

    constexpr double nodeScale = 1000000.0;
    std::map<GraphNodeKey, std::size_t> nodeIds;
    std::vector<Clipper2Lib::PointD> nodes;
    std::set<std::pair<std::size_t, std::size_t>> undirectedEdges;
    auto nodeId = [&](const Clipper2Lib::PointD& point) {
        const GraphNodeKey key {static_cast<std::int64_t>(std::llround(point.x * nodeScale)),
            static_cast<std::int64_t>(std::llround(point.y * nodeScale))};
        const auto found = nodeIds.find(key);
        if (found != nodeIds.end()) return found->second;
        const std::size_t id = nodes.size();
        nodeIds.emplace(key, id); nodes.push_back(point); return id;
    };
    for (auto& segment : segments) {
        std::sort(segment.cuts.begin(), segment.cuts.end());
        segment.cuts.erase(std::unique(segment.cuts.begin(), segment.cuts.end(),
            [](double a, double b) { return std::abs(a - b) < 1e-9; }), segment.cuts.end());
        for (std::size_t index = 1; index < segment.cuts.size(); ++index) {
            const auto interpolate = [&](double t) { return Clipper2Lib::PointD {
                segment.a.x + (segment.b.x - segment.a.x) * t,
                segment.a.y + (segment.b.y - segment.a.y) * t}; };
            const std::size_t a = nodeId(interpolate(segment.cuts[index - 1]));
            const std::size_t b = nodeId(interpolate(segment.cuts[index]));
            if (a != b) undirectedEdges.insert(std::minmax(a, b));
        }
    }

    std::vector<std::vector<std::size_t>> outgoing(nodes.size());
    for (const auto [a, b] : undirectedEdges) { outgoing[a].push_back(b); outgoing[b].push_back(a); }
    for (std::size_t node = 0; node < outgoing.size(); ++node)
        std::sort(outgoing[node].begin(), outgoing[node].end(), [&](std::size_t a, std::size_t b) {
            return std::atan2(nodes[a].y - nodes[node].y, nodes[a].x - nodes[node].x) <
                std::atan2(nodes[b].y - nodes[node].y, nodes[b].x - nodes[node].x);
        });

    std::set<std::pair<std::size_t, std::size_t>> visited;
    Clipper2Lib::PathsD faces;
    for (const auto [startA, startB] : undirectedEdges) for (const bool reverse : {false, true}) {
        const std::size_t initialA = reverse ? startB : startA;
        const std::size_t initialB = reverse ? startA : startB;
        if (visited.contains({initialA, initialB})) continue;
        Clipper2Lib::PathD face;
        std::size_t previous = initialA, current = initialB;
        for (std::size_t guard = 0; guard <= undirectedEdges.size() * 2 + 1; ++guard) {
            if (visited.contains({previous, current})) break;
            visited.insert({previous, current}); face.push_back(nodes[previous]);
            const auto& choices = outgoing[current];
            const auto reverseIterator = std::find(choices.begin(), choices.end(), previous);
            if (reverseIterator == choices.end() || choices.empty()) break;
            const std::size_t reverseIndex = std::distance(choices.begin(), reverseIterator);
            const std::size_t next = choices[(reverseIndex + choices.size() - 1) % choices.size()];
            previous = current; current = next;
            if (previous == initialA && current == initialB) break;
        }
        if (face.size() < 3 || previous != initialA || current != initialB) continue;
        double twiceArea = 0, centroidX = 0, centroidY = 0;
        for (std::size_t index = 0; index < face.size(); ++index) {
            const auto& a = face[index]; const auto& b = face[(index + 1) % face.size()];
            const double term = a.x * b.y - b.x * a.y;
            twiceArea += term; centroidX += (a.x + b.x) * term; centroidY += (a.y + b.y) * term;
        }
        if (twiceArea <= 1e-8) continue;
        const Clipper2Lib::PointD centroid {centroidX / (3 * twiceArea), centroidY / (3 * twiceArea)};
        if (pointInEvenOddDomain(centroid, domains)) faces.push_back(std::move(face));
    }
    encodeClosedFaces(faces);
    return !faces.empty();
}

} // extern "C"

bool segmentsShareLength(const Clipper2Lib::PointD& first,
    const Clipper2Lib::PointD& second, const Clipper2Lib::PointD& third,
    const Clipper2Lib::PointD& fourth) {
    const double ax = second.x - first.x, ay = second.y - first.y;
    const double bx = fourth.x - third.x, by = fourth.y - third.y;
    const double aLength = std::hypot(ax, ay), bLength = std::hypot(bx, by);
    if (aLength < 1e-8 || bLength < 1e-8) return false;
    constexpr double tolerance = 1e-5;
    if (std::abs(ax * by - ay * bx) > tolerance * aLength * bLength) return false;
    const auto distanceToLine = [&](const Clipper2Lib::PointD& point) {
        return std::abs(ax * (point.y - first.y) - ay * (point.x - first.x)) / aLength;
    };
    if (distanceToLine(third) > tolerance || distanceToLine(fourth) > tolerance) return false;
    const auto project = [&](const Clipper2Lib::PointD& point) {
        return ((point.x - first.x) * ax + (point.y - first.y) * ay) /
            (aLength * aLength);
    };
    const double start = std::max(0.0, std::min(project(third), project(fourth)));
    const double end = std::min(1.0, std::max(project(third), project(fourth)));
    return (end - start) * aLength > tolerance;
}

// 统计 result 闭合面编码中面积低于阈值的环数，作为候选连接的比较指标。
std::size_t countEncodedProblemFaces(double averageCellArea) {
    if (result.empty()) return 0;
    std::size_t problems = 0;
    std::size_t cursor = 1;
    const std::size_t faceCount = static_cast<std::size_t>(result[0]);
    for (std::size_t faceIndex = 0; faceIndex < faceCount && cursor < result.size(); ++faceIndex) {
        const std::size_t ringCount = static_cast<std::size_t>(result[cursor++]);
        for (std::size_t ringIndex = 0; ringIndex < ringCount && cursor < result.size(); ++ringIndex) {
            const std::size_t pointCount = static_cast<std::size_t>(result[cursor++]);
            if (cursor + pointCount * 2 > result.size()) return false;
            Clipper2Lib::PathD ring;
            ring.reserve(pointCount);
            for (std::size_t pointIndex = 0; pointIndex < pointCount; ++pointIndex) {
                ring.push_back({result[cursor], result[cursor + 1]});
                cursor += 2;
            }
            double twiceArea = 0;
            for (std::size_t index = 0; index < ring.size(); ++index) {
                const auto& a = ring[index]; const auto& b = ring[(index + 1) % ring.size()];
                twiceArea += a.x * b.y - b.x * a.y;
            }
            const double area = std::abs(twiceArea) * 0.5;
            if (area < averageCellArea) ++problems;
        }
    }
    return problems;
}

std::vector<double> encodePathInput(const Clipper2Lib::PathsD& paths) {
    std::vector<double> values {static_cast<double>(paths.size())};
    for (const auto& path : paths) {
        values.push_back(static_cast<double>(path.size()));
        for (const auto& point : path) { values.push_back(point.x); values.push_back(point.y); }
    }
    return values;
}

// 先将河流端点吸附到容差内最近的域边/其他河流，再复用闭合面构建；不改调用方输入。
extern "C" EMSCRIPTEN_KEEPALIVE int river_constraint_faces_snapped(
    const double* domainValues, std::size_t domainLength,
    const double* riverValues, std::size_t riverLength, double snapTolerance) {
    const Clipper2Lib::PathsD domains = decodePaths(domainValues, domainLength);
    Clipper2Lib::PathsD rivers = decodeOpenPaths(riverValues, riverLength);
    if (domains.empty() || snapTolerance < 0) return 0;
    const double snapSquared = snapTolerance * snapTolerance;
    for (std::size_t pathIndex = 0; pathIndex < rivers.size(); ++pathIndex) {
        for (const bool first : {true, false}) {
            auto& endpoint = first ? rivers[pathIndex].front() : rivers[pathIndex].back();
            Clipper2Lib::PointD nearest = endpoint;
            double bestSquared = snapSquared + 1e-12;
            const auto inspect = [&](const Clipper2Lib::PathsD& paths,
                std::size_t excludedPath, bool closed) {
                for (std::size_t candidateIndex = 0; candidateIndex < paths.size(); ++candidateIndex) {
                    if (candidateIndex == excludedPath) continue;
                    const auto& path = paths[candidateIndex];
                    const std::size_t segmentCount = closed ? path.size() : path.size() - 1;
                    for (std::size_t segmentIndex = 0; segmentIndex < segmentCount; ++segmentIndex) {
                        const auto candidate = nearestPointOnSegment(endpoint,
                            path[segmentIndex], path[(segmentIndex + 1) % path.size()]);
                        const double distance = squaredDistance(endpoint, candidate);
                        if (distance < bestSquared) { bestSquared = distance; nearest = candidate; }
                    }
                }
            };
            inspect(domains, std::numeric_limits<std::size_t>::max(), true);
            inspect(rivers, pathIndex, false);
            if (bestSquared <= snapSquared) endpoint = nearest;
        }
    }
    const auto packedDomains = encodePathInput(domains);
    const auto packedRivers = encodePathInput(rivers);
    return river_constraint_faces(packedDomains.data(), packedDomains.size(),
        packedRivers.data(), packedRivers.size());
}

extern "C" {

// 初始化连接线筛选任务，计算已有河流造成的小面基线；averageCellArea 为面积阈值。
// 返回 1 成功、0 无效；begin 会覆盖上一个 fragmentJob。
EMSCRIPTEN_KEEPALIVE int fragment_filter_begin(
    const double* domainValues, std::size_t domainLength,
    const double* riverValues, std::size_t riverLength,
    const double* candidateValues, std::size_t candidateLength,
    double averageCellArea) {
    fragmentJob = {};
    fragmentJob.domains = decodePaths(domainValues, domainLength);
    fragmentJob.rivers = clipOpenPathsToDomain(
        decodeOpenPaths(riverValues, riverLength), fragmentJob.domains);
    fragmentJob.candidates = clipOpenPathsToDomain(
        decodeOpenPaths(candidateValues, candidateLength), fragmentJob.domains);
    fragmentJob.averageCellArea = averageCellArea;
    if (fragmentJob.domains.empty() || averageCellArea <= 0) return 0;
    const auto domains = encodePathInput(fragmentJob.domains);
    const auto lines = encodePathInput(fragmentJob.rivers);
    if (river_constraint_faces(domains.data(), domains.size(), lines.data(), lines.size()))
        fragmentJob.problemCount = countEncodedProblemFaces(averageCellArea);
    return 1;
}

// 最多试 limit 条候选：不增加问题环数才接受，同一起点接受后跳过其他候选。
// 闭合面构建失败时当前实现也接受候选；返回累计处理游标，结果在 finish 时统一编码。
EMSCRIPTEN_KEEPALIVE std::size_t fragment_filter_run_batch(std::size_t limit) {
    const std::size_t end = std::min(fragmentJob.candidates.size(), fragmentJob.next + limit);
    while (fragmentJob.next < end) {
        const auto& candidate = fragmentJob.candidates[fragmentJob.next];
        const auto originResolved = !candidate.empty() && std::any_of(
            fragmentJob.resolvedOrigins.begin(), fragmentJob.resolvedOrigins.end(),
            [&](const auto& origin) {
                return squaredDistance(origin, candidate.front()) <= 1e-10;
            });
        if (originResolved) {
            ++fragmentJob.next;
            continue;
        }
        Clipper2Lib::PathsD trial = fragmentJob.rivers;
        trial.insert(trial.end(), fragmentJob.accepted.begin(), fragmentJob.accepted.end());
        trial.push_back(candidate);
        const auto domains = encodePathInput(fragmentJob.domains);
        const auto lines = encodePathInput(trial);
        const bool formedFaces = river_constraint_faces(domains.data(), domains.size(),
            lines.data(), lines.size()) != 0;
        const std::size_t trialProblemCount = formedFaces
            ? countEncodedProblemFaces(fragmentJob.averageCellArea) : fragmentJob.problemCount;
        if (!formedFaces || trialProblemCount <= fragmentJob.problemCount) {
            fragmentJob.accepted.push_back(candidate);
            if (!candidate.empty()) fragmentJob.resolvedOrigins.push_back(candidate.front());
            fragmentJob.problemCount = trialProblemCount;
        }
        ++fragmentJob.next;
    }
    return fragmentJob.next;
}

EMSCRIPTEN_KEEPALIVE std::size_t fragment_filter_total() {
    return fragmentJob.candidates.size();
}

// 输出已接受开放线并清理任务；输出保留在 result 中，originalCount 为 0。
EMSCRIPTEN_KEEPALIVE void fragment_filter_finish() {
    encodeOpenPaths(fragmentJob.accepted, 0);
    fragmentJob = {};
}

// 批量裁剪 cell 到同一域；cell 输入 [cell数,(点数,x/y...)...]，
// 输出按 cell 顺序追加多多边形编码，保留孔洞和分离组件。返回 1/0 表示成功/失败。
EMSCRIPTEN_KEEPALIVE int clip_cells(
    const double* domainValues, std::size_t domainLength,
    const double* cellValues, std::size_t cellLength) {
    const Clipper2Lib::PathsD domain = decodePaths(domainValues, domainLength);
    if (domain.empty() || !cellValues || cellLength == 0) return 0;
    std::size_t cursor = 0;
    const auto cellCount = static_cast<std::size_t>(cellValues[cursor++]);
    result.clear();
    result.push_back(static_cast<double>(cellCount));
    for (std::size_t cellIndex = 0; cellIndex < cellCount; ++cellIndex) {
        if (cursor >= cellLength) return 0;
        const auto pointCount = static_cast<std::size_t>(cellValues[cursor++]);
        Clipper2Lib::PathD cell;
        cell.reserve(pointCount);
        for (std::size_t pointIndex = 0; pointIndex < pointCount; ++pointIndex) {
            if (cursor + 1 >= cellLength) return 0;
            cell.push_back({cellValues[cursor], cellValues[cursor + 1]});
            cursor += 2;
        }
        Clipper2Lib::ClipperD clipper(4);
        clipper.AddSubject(domain);
        clipper.AddClip({cell});
        Clipper2Lib::PolyTreeD tree;
        if (!clipper.Execute(Clipper2Lib::ClipType::Intersection,
            Clipper2Lib::FillRule::EvenOdd, tree)) return 0;
        std::vector<std::vector<Clipper2Lib::PathD>> polygons;
        collectPolygons(tree, polygons);
        appendPolygons(polygons);
    }
    return 1;
}

/** 建立规则 Hex 格与源域空间索引，sourceValues 见 decodeOwnedPolygons。
 * targetCellCount 是估算采样密度：以源面积反推半径，不保证最终原子数恰好相等。
 * 实际格点覆盖矩形外的一圈用于边缘裁剪，格点总数最多 12000000。
 * 返回 1 成功、0 无效；尚不输出最终多边形。
 */
EMSCRIPTEN_KEEPALIVE int hex_resample_begin(
    const double* sourceValues, std::size_t sourceLength,
    double areaX, double areaY, double areaWidth, double areaHeight,
    std::size_t targetCellCount) {
    hexJob = {};
    if (areaWidth <= 0 || areaHeight <= 0 || targetCellCount == 0 ||
        !decodeOwnedPolygons(sourceValues, sourceLength,
            hexJob.sources, hexJob.ownerCount)) return 0;
    std::uint32_t hardDomainCount = 0;
    for (const auto& source : hexJob.sources)
        hardDomainCount = std::max(hardDomainCount, source.hardDomain + 1);
    hexJob.hardDomains.resize(hardDomainCount);
    hexJob.discardableDomains.assign(hardDomainCount, false);
    hexJob.ownerDomains.assign(hexJob.ownerCount, 0);
    for (const auto& source : hexJob.sources) {
        hexJob.ownerDomains[source.owner] = source.hardDomain;
        auto& domain = hexJob.hardDomains[source.hardDomain];
        domain.insert(domain.end(), source.rings.begin(), source.rings.end());
    }
    hexJob.x = areaX; hexJob.y = areaY;
    hexJob.width = areaWidth; hexJob.height = areaHeight;
    constexpr double hexAreaFactor = 2.598076211353316;
    double sampledArea = 0;
    for (const auto& source : hexJob.sources) {
        double sourceArea = 0;
        for (const auto& ring : source.rings) sourceArea += Clipper2Lib::Area(ring);
        sampledArea += std::abs(sourceArea);
    }
    if (!std::isfinite(sampledArea) || sampledArea <= 1e-9) return 0;
    hexJob.radius = std::sqrt(sampledArea /
        (hexAreaFactor * static_cast<double>(targetCellCount)));
    if (!std::isfinite(hexJob.radius) || hexJob.radius <= 1e-9) return 0;
    hexJob.columnStep = 1.5 * hexJob.radius;
    hexJob.rowStep = std::sqrt(3.0) * hexJob.radius;
    hexJob.columns = static_cast<std::uint32_t>(
        std::ceil((areaWidth + 4 * hexJob.radius) / hexJob.columnStep)) + 1;
    hexJob.rows = static_cast<std::uint32_t>(
        std::ceil((areaHeight + 3 * hexJob.rowStep) / hexJob.rowStep)) + 1;
    const std::size_t total = static_cast<std::size_t>(hexJob.columns) * hexJob.rows;
    if (!total || total > 12000000) { hexJob = {}; return 0; }
    hexJob.owners.assign(total, -1);

    // A fixed coarse index keeps point ownership close to O(number of samples).
    hexJob.bucketColumns = std::min<std::uint32_t>(256, std::max<std::uint32_t>(8,
        static_cast<std::uint32_t>(std::sqrt(static_cast<double>(hexJob.sources.size())) * 2)));
    hexJob.bucketRows = std::max<std::uint32_t>(8, static_cast<std::uint32_t>(
        std::ceil(hexJob.bucketColumns * areaHeight / areaWidth)));
    hexJob.bucketRows = std::min<std::uint32_t>(256, hexJob.bucketRows);
    hexJob.buckets.resize(static_cast<std::size_t>(hexJob.bucketColumns) * hexJob.bucketRows);
    const auto bucketX = [&](double x) {
        return std::clamp<std::int32_t>(static_cast<std::int32_t>(
            std::floor((x - areaX) / areaWidth * hexJob.bucketColumns)),
            0, static_cast<std::int32_t>(hexJob.bucketColumns) - 1);
    };
    const auto bucketY = [&](double y) {
        return std::clamp<std::int32_t>(static_cast<std::int32_t>(
            std::floor((y - areaY) / areaHeight * hexJob.bucketRows)),
            0, static_cast<std::int32_t>(hexJob.bucketRows) - 1);
    };
    for (std::uint32_t sourceIndex = 0; sourceIndex < hexJob.sources.size(); ++sourceIndex) {
        const auto& source = hexJob.sources[sourceIndex];
        for (std::int32_t row = bucketY(source.minY); row <= bucketY(source.maxY); ++row)
            for (std::int32_t column = bucketX(source.minX); column <= bucketX(source.maxX); ++column)
                hexJob.buckets[static_cast<std::size_t>(row) * hexJob.bucketColumns + column]
                    .push_back(sourceIndex);
    }
    return 1;
}

// 最多检查 limit 个格心，空间桶过滤后用偶奇填充找源 owner；不在这里执行边缘裁剪。
// 返回累计游标；sampledCount 只统计命中源域的格心，不能当作最终碎片数。
EMSCRIPTEN_KEEPALIVE std::size_t hex_resample_run_batch(std::size_t limit) {
    const std::size_t total = hexJob.owners.size();
    const std::size_t end = std::min(total, hexJob.next + std::max<std::size_t>(1, limit));
    while (hexJob.next < end) {
        const std::size_t index = hexJob.next++;
        const std::uint32_t column = static_cast<std::uint32_t>(index / hexJob.rows);
        const std::uint32_t row = static_cast<std::uint32_t>(index % hexJob.rows);
        const double x = hexJob.x - 2 * hexJob.radius + column * hexJob.columnStep;
        const double y = hexJob.y - hexJob.rowStep + row * hexJob.rowStep +
            (column & 1u ? hexJob.rowStep * .5 : 0);
        // Keep one lattice halo around the work rectangle. Its ownership is
        // sampled at the closest interior point and the final contours are
        // clipped back to the exact rectangle, so no uncovered border strip
        // remains merely because the nearest hex center lies outside it.
        const double sampleX = std::clamp(x, hexJob.x + 1e-9,
            hexJob.x + hexJob.width - 1e-9);
        const double sampleY = std::clamp(y, hexJob.y + 1e-9,
            hexJob.y + hexJob.height - 1e-9);
        const auto bucketColumn = std::clamp<std::int32_t>(static_cast<std::int32_t>(
            std::floor((sampleX - hexJob.x) / hexJob.width * hexJob.bucketColumns)),
            0, static_cast<std::int32_t>(hexJob.bucketColumns) - 1);
        const auto bucketRow = std::clamp<std::int32_t>(static_cast<std::int32_t>(
            std::floor((sampleY - hexJob.y) / hexJob.height * hexJob.bucketRows)),
            0, static_cast<std::int32_t>(hexJob.bucketRows) - 1);
        const Clipper2Lib::PointD point{sampleX, sampleY};
        for (const std::uint32_t sourceIndex :
            hexJob.buckets[static_cast<std::size_t>(bucketRow) * hexJob.bucketColumns + bucketColumn]) {
            const auto& source = hexJob.sources[sourceIndex];
            if (sampleX < source.minX || sampleX > source.maxX ||
                sampleY < source.minY || sampleY > source.maxY) continue;
            if (pointInEvenOddDomain(point, source.rings)) {
                hexJob.owners[index] = static_cast<std::int32_t>(source.owner);
                ++hexJob.sampledCount;
                break;
            }
        }
    }
    return hexJob.next;
}

EMSCRIPTEN_KEEPALIVE std::size_t hex_resample_total() { return hexJob.owners.size(); }

EMSCRIPTEN_KEEPALIVE std::size_t hex_resample_sampled() { return hexJob.sampledCount; }

// 每个 hardDomain 一个非零/零标记，允许/禁止丢弃未命中格心的微小域；长度必须匹配。
EMSCRIPTEN_KEEPALIVE int hex_resample_set_domain_policy(const double* values, std::size_t length) {
    if (!values || length != hexJob.hardDomains.size()) return 0;
    for (std::size_t i = 0; i < length; ++i) hexJob.discardableDomains[i] = values[i] != 0;
    return 1;
}

// 设置后续分区的低频形状变化（夹到0..1）和随机种子，不扭曲规则 Hex 顶点。
EMSCRIPTEN_KEEPALIVE int hex_resample_set_shape_options(double variation,std::uint32_t seed) {
    hexJob.shapeRandomness=std::clamp(variation,0.0,1.0);hexJob.shapeSeed=seed?seed:1;return 1;
}

/** 采样完成后按原 owner 分配逻辑分区，requestedCounts 按 owner 索引提供数量。
 * 只能沿原格邻接生长，各组件至少一组；请求数会受可用格点数限制。
 * 更新 hexJob 的 owner/domain 映射，最终裁剪和图输出仍由 finish 完成。返回 1/0。
 */
EMSCRIPTEN_KEEPALIVE int hex_partition_domains(
    const double* requestedCounts, std::size_t requestedLength) {
    if (!requestedCounts || requestedLength < hexJob.ownerCount || hexJob.owners.empty() ||
        hexJob.next < hexJob.owners.size()) return 0;
    const auto originalOwners = hexJob.owners;
    std::vector<std::int32_t> finalOwners(hexJob.owners.size(), -1);
    std::vector<std::uint32_t> finalDomains;
    std::uint32_t nextOwner = 0;
    const auto neighborsOf = [&](std::size_t index) {
        const std::int32_t column = static_cast<std::int32_t>(index / hexJob.rows);
        const std::int32_t row = static_cast<std::int32_t>(index % hexJob.rows);
        const std::int32_t odd = column & 1;
        const std::int32_t offsets[6][2] = {
            {1, odd}, {0, 1}, {-1, odd}, {-1, odd - 1}, {0, -1}, {1, odd - 1}
        };
        std::vector<std::size_t> output;
        output.reserve(6);
        for (const auto& offset : offsets) {
            const auto nextColumn = column + offset[0], nextRow = row + offset[1];
            if (nextColumn < 0 || nextRow < 0 ||
                nextColumn >= static_cast<std::int32_t>(hexJob.columns) ||
                nextRow >= static_cast<std::int32_t>(hexJob.rows)) continue;
            output.push_back(static_cast<std::size_t>(nextColumn) * hexJob.rows + nextRow);
        }
        return output;
    };
    for (std::uint32_t sourceOwner = 0; sourceOwner < hexJob.ownerCount; ++sourceOwner) {
        std::vector<std::size_t> atoms;
        for (std::size_t index = 0; index < originalOwners.size(); ++index)
            if (originalOwners[index] == static_cast<std::int32_t>(sourceOwner)) atoms.push_back(index);
        if (atoms.empty()) {
            const auto domain = hexJob.ownerDomains[sourceOwner];
            if (!hexJob.discardableDomains[domain] && !hexJob.boundaryOnlyOwners.contains(domain)) {
                hexJob.boundaryOnlyOwners.emplace(domain, nextOwner++);
                finalDomains.push_back(domain);
            }
            continue;
        }
        const std::size_t target = std::clamp<std::size_t>(
            static_cast<std::size_t>(std::max(1.0, std::floor(requestedCounts[sourceOwner]))),
            1, atoms.size());
        // All intensities, including zero, use the same seeds and algorithm.
        {
            std::unordered_map<std::size_t,std::size_t> local;
            std::vector<Point> centers;centers.reserve(atoms.size());
            for(std::size_t i=0;i<atoms.size();++i){local.emplace(atoms[i],i);
                const auto column=atoms[i]/hexJob.rows,row=atoms[i]%hexJob.rows;
                centers.push_back({hexJob.x-2*hexJob.radius+column*hexJob.columnStep,
                    hexJob.y-hexJob.rowStep+row*hexJob.rowStep+(column&1u?hexJob.rowStep*.5:0)});}
            std::vector<std::vector<std::size_t>> graph(atoms.size());
            for(std::size_t i=0;i<atoms.size();++i)for(const auto next:neighborsOf(atoms[i])){
                const auto found=local.find(next);if(found!=local.end())graph[i].push_back(found->second);}
            std::vector<bool> seen(atoms.size(),false);std::vector<std::vector<std::size_t>> components;
            for(std::size_t start=0;start<atoms.size();++start)if(!seen[start]){
                std::vector<std::size_t> nodes{start};seen[start]=true;
                for(std::size_t head=0;head<nodes.size();++head)for(const auto next:graph[nodes[head]])
                    if(!seen[next]){seen[next]=true;nodes.push_back(next);}
                components.push_back(std::move(nodes));
            }
            std::vector<std::size_t> counts(components.size(),1);
            std::priority_queue<std::pair<double,std::size_t>> allocation;
            for(std::size_t i=0;i<components.size();++i)if(components[i].size()>1)allocation.emplace(components[i].size(),i);
            const auto total=std::max(target,components.size());
            for(auto count=components.size();count<total;++count){
                const auto id=allocation.top().second;allocation.pop();++counts[id];
                if(counts[id]<components[id].size())allocation.emplace(static_cast<double>(components[id].size())/counts[id],id);
            }
            const auto labels=compactHexGroups(centers,graph,components,counts,hexJob.shapeRandomness,
                hexJob.shapeSeed^(sourceOwner*0x9e3779b9u));
            for(std::size_t i=0;i<atoms.size();++i)finalOwners[atoms[i]]=static_cast<std::int32_t>(nextOwner+labels[i]);
            for(std::size_t i=0;i<total;++i)finalDomains.push_back(hexJob.ownerDomains[sourceOwner]);
            nextOwner+=static_cast<std::uint32_t>(total);
        }
    }
    hexJob.owners = std::move(finalOwners);
    hexJob.ownerCount = nextOwner;
    hexJob.ownerDomains = std::move(finalDomains);
    hexJob.sampledCount = std::count_if(hexJob.owners.begin(), hexJob.owners.end(),
        [](const auto owner) { return owner >= 0; });
    return nextOwner > 0 ? 1 : 0;
}

/** 采样收尾：处理未命中格心的小域策略，再调用 finishClippedHexGraph。
 * 只允许显式 discardable 的域走丢弃/并入分支，受保护域保留边界根。
 * 成功输出几何、邻接、内缩候选和原子记录并清空 hexJob；失败返回 0。
 */
EMSCRIPTEN_KEEPALIVE int hex_resample_finish() {
    if (hexJob.owners.empty() || hexJob.next < hexJob.owners.size()) return 0;
    // Only explicitly discardable tiny islands may disappear when no lattice
    // center lands inside. Protected narrow domains keep a clipped-slot root.
    std::vector<bool> sampledDomains(hexJob.hardDomains.size(), false);
    for (const auto owner : hexJob.owners) if (owner >= 0) {
        const auto logicalOwner = static_cast<std::uint32_t>(owner);
        if (logicalOwner < hexJob.ownerDomains.size() &&
            hexJob.ownerDomains[logicalOwner] < sampledDomains.size())
            sampledDomains[hexJob.ownerDomains[logicalOwner]] = true;
    }
    for (std::uint32_t domain = 0; domain < sampledDomains.size(); ++domain) {
        if (sampledDomains[domain] || hexJob.hardDomains[domain].empty()) continue;
        if (!hexJob.discardableDomains[domain]) {
            if (!hexJob.boundaryOnlyOwners.contains(domain)) {
                const auto owner = std::find(hexJob.ownerDomains.begin(), hexJob.ownerDomains.end(), domain);
                if (owner == hexJob.ownerDomains.end()) return 0;
                hexJob.boundaryOnlyOwners.emplace(domain,
                    static_cast<std::uint32_t>(owner - hexJob.ownerDomains.begin()));
            }
            continue;
        }
        const auto source = std::find_if(hexJob.sources.begin(), hexJob.sources.end(),
            [&](const auto& candidate) { return candidate.hardDomain == domain; });
        if (source == hexJob.sources.end()) continue;
        const double x = (source->minX + source->maxX) * .5;
        const double y = (source->minY + source->maxY) * .5;
        const auto baseColumn = static_cast<std::int32_t>(std::llround(
            (x - (hexJob.x - 2 * hexJob.radius)) / hexJob.columnStep));
        std::int32_t targetOwner = -1;
        for (std::int32_t radius = 0; radius <= 32 && targetOwner < 0; ++radius) {
            for (std::int32_t column = baseColumn - radius;
                column <= baseColumn + radius && targetOwner < 0; ++column) {
                if (column < 0 || column >= static_cast<std::int32_t>(hexJob.columns)) continue;
                const double offset = column & 1 ? hexJob.rowStep * .5 : 0;
                const auto baseRow = static_cast<std::int32_t>(std::llround(
                    (y - (hexJob.y - hexJob.rowStep) - offset) / hexJob.rowStep));
                for (std::int32_t row = baseRow - radius; row <= baseRow + radius; ++row) {
                    if (row < 0 || row >= static_cast<std::int32_t>(hexJob.rows)) continue;
                    const auto candidate = hexJob.owners[
                        static_cast<std::size_t>(column) * hexJob.rows + row];
                    if (candidate >= 0) { targetOwner = candidate; break; }
                }
            }
        }
        if (targetOwner < 0) continue;
        if (static_cast<std::size_t>(targetOwner) >= hexJob.ownerDomains.size()) continue;
        const auto targetDomainId = hexJob.ownerDomains[static_cast<std::size_t>(targetOwner)];
        if (targetDomainId >= hexJob.hardDomains.size() || targetDomainId == domain) continue;
        auto& targetDomain = hexJob.hardDomains[targetDomainId];
        targetDomain.insert(targetDomain.end(), hexJob.hardDomains[domain].begin(),
            hexJob.hardDomains[domain].end());
        hexJob.hardDomains[domain].clear();
    }
    return finishClippedHexGraph();
}
}
