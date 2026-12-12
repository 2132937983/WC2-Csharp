// Included inside geometry.cpp's private namespace. Boundary connectivity is
// defined by explicit Hex side IDs and their clipped intervals, never by a
// nearest polygon, a bounding-box overlap, or a center outside a clipped piece.
/** 把 hexJob 的规则格/源域采样转为持久原子图及最终逻辑地块多边形。
 * 前提：begin 和全部 run_batch 已完成，可选 partition_domains 已更新归属。
 * 成功返回1，按序写 result：owner多边形 → owner邻接 → 内缩候选 →
 * 版本4格参数/原子记录/原子边；具体变长字段由 geometry-worker.js 对称解码。
 * 失败返回0，可能已有局部输出，调用方必须检查状态。成功后清空 hexJob。
 * 注意：裁剪可能把一个格切为多个原子，最终原子数不等于格心命中数。
 */
int finishClippedHexGraph() {
    using Paths = Clipper2Lib::PathsD;
    using Path = Clipper2Lib::PathD;
    constexpr double scale = 1048576.0;
    constexpr double pi = 3.14159265358979323846;
    const auto keyOf = [](const Clipper2Lib::PointD& p) {
        return GraphNodeKey{static_cast<std::int64_t>(std::llround(p.x * scale)),
            static_cast<std::int64_t>(std::llround(p.y * scale))};
    };
    const auto centerOf = [&](std::uint32_t slot) {
        const auto column = slot / hexJob.rows, row = slot % hexJob.rows;
        return Clipper2Lib::PointD{
            hexJob.x - 2 * hexJob.radius + column * hexJob.columnStep,
            hexJob.y - hexJob.rowStep + row * hexJob.rowStep +
                (column & 1u ? hexJob.rowStep * .5 : 0)};
    };
    const auto hexagonOf = [&](std::uint32_t slot) {
        const auto center = centerOf(slot);
        Path path;
        for (int side = 0; side < 6; ++side) {
            const auto key = keyOf({center.x + std::cos(side * pi / 3) * hexJob.radius,
                center.y + std::sin(side * pi / 3) * hexJob.radius});
            path.push_back({key.x / scale, key.y / scale});
        }
        return path;
    };
    const auto neighborOf = [&](std::uint32_t slot, int side) -> std::int32_t {
        const auto column = static_cast<std::int32_t>(slot / hexJob.rows);
        const auto row = static_cast<std::int32_t>(slot % hexJob.rows), odd = column & 1;
        const std::int32_t offsets[6][2] = {
            {1, odd}, {0, 1}, {-1, odd}, {-1, odd - 1}, {0, -1}, {1, odd - 1}};
        const auto x = column + offsets[side][0], y = row + offsets[side][1];
        if (x < 0 || y < 0 || x >= static_cast<std::int32_t>(hexJob.columns) ||
            y >= static_cast<std::int32_t>(hexJob.rows)) return -1;
        return x * static_cast<std::int32_t>(hexJob.rows) + y;
    };
    struct Span { double first, second; };
    // Piece 保存被裁碎的实际几何及其落在原六条格边上的参数区间。
    // Atom.piece=-1 表示完整Hex，可用格参数重建，不额外存一份多边形。
    struct Piece { Paths paths; std::array<std::vector<Span>, 6> sides; };
    // initial 是格心给出的初始owner；owner 是经过主组件筛选/传播后的最终owner。
    // slot 与原规则格对应；多个原子可共享slot，但不因此自动视为连通。
    struct Atom {
        std::uint32_t slot, domain;
        std::int32_t initial, owner, piece;
        double area;
    };
    struct Edge {
        std::uint32_t first, second, rank;
        double length;
        Clipper2Lib::PointD a, b;
    };
    std::vector<Atom> atoms;
    std::vector<Piece> pieces;
    std::vector<std::int32_t> slotFirst(hexJob.owners.size(), -1);
    std::map<std::uint32_t, std::vector<std::uint32_t>> splitSlots;
    std::vector<std::set<std::uint32_t>> boundarySlots(hexJob.hardDomains.size());
    const auto addAtom = [&](Atom atom) {
        const auto id = static_cast<std::uint32_t>(atoms.size());
        atoms.push_back(atom);
        auto& first = slotFirst[atom.slot];
        if (first < 0) first = static_cast<std::int32_t>(id);
        else {
            auto& split = splitSlots[atom.slot];
            if (split.empty()) split.push_back(static_cast<std::uint32_t>(first));
            split.push_back(id);
        }
    };

    // Canonical domain rings, including holes, have the same semantics during
    // center sampling and clipping. Mark only the narrow band near source edges.
    for (std::uint32_t domain = 0; domain < hexJob.hardDomains.size(); ++domain) {
        auto& rings = hexJob.hardDomains[domain];
        if (rings.empty()) continue;
        Clipper2Lib::ClipperD normalizer(6);
        normalizer.AddSubject(rings);
        Paths canonical;
        if (!normalizer.Execute(Clipper2Lib::ClipType::Union,
            Clipper2Lib::FillRule::EvenOdd, canonical)) return 0;
        rings = std::move(canonical);
        auto& marked = boundarySlots[domain];
        for (const auto& ring : rings) for (std::size_t i = 0; i < ring.size(); ++i) {
            const auto a = ring[i], b = ring[(i + 1) % ring.size()];
            const auto steps = std::max<std::size_t>(1, static_cast<std::size_t>(
                std::ceil(std::hypot(b.x - a.x, b.y - a.y) / (hexJob.radius * .5))));
            for (std::size_t step = 0; step <= steps; ++step) {
                const double t = static_cast<double>(step) / steps;
                const double x = a.x + (b.x - a.x) * t, y = a.y + (b.y - a.y) * t;
                const auto column = static_cast<std::int32_t>(std::llround(
                    (x - (hexJob.x - 2 * hexJob.radius)) / hexJob.columnStep));
                for (auto c = column - 1; c <= column + 1; ++c) {
                    if (c < 0 || c >= static_cast<std::int32_t>(hexJob.columns)) continue;
                    const auto row = static_cast<std::int32_t>(std::llround(
                        (y - (hexJob.y - hexJob.rowStep) - (c & 1 ? hexJob.rowStep * .5 : 0)) /
                        hexJob.rowStep));
                    for (auto r = row - 1; r <= row + 1; ++r)
                        if (r >= 0 && r < static_cast<std::int32_t>(hexJob.rows))
                            marked.insert(static_cast<std::uint32_t>(c) * hexJob.rows + r);
                }
            }
        }
    }
    // ① 内部完整Hex直接登记；仅对源边界附近的窄带做精确布尔裁剪，
    // 避免对数百万内部格重复执行 Clipper。
    const double fullArea = 2.598076211353316 * hexJob.radius * hexJob.radius;
    for (std::uint32_t slot = 0; slot < hexJob.owners.size(); ++slot) {
        const auto owner = hexJob.owners[slot];
        if (owner < 0) continue;
        const auto domain = hexJob.ownerDomains[owner];
        if (hexJob.hardDomains[domain].empty() || boundarySlots[domain].contains(slot)) continue;
        const auto center = centerOf(slot);
        if (center.x + hexJob.radius < hexJob.x || center.x - hexJob.radius > hexJob.x + hexJob.width ||
            center.y + hexJob.rowStep * .5 < hexJob.y ||
            center.y - hexJob.rowStep * .5 > hexJob.y + hexJob.height) continue;
        addAtom({slot, domain, owner, -1, -1, fullArea});
    }

    // ② 裁剪边界格：每个连通polygon（含孔）登记为独立原子。
    // 六条格边记录参数区间，新增的域切边另存，供后续精确建立接触。
    using SegmentKey = std::pair<GraphNodeKey, GraphNodeKey>;
    std::map<std::pair<std::uint32_t, SegmentKey>, std::vector<std::uint32_t>> cutSides;
    for (std::uint32_t domain = 0; domain < boundarySlots.size(); ++domain) {
        for (const auto slot : boundarySlots[domain]) {
            const auto hexagon = hexagonOf(slot);
            Clipper2Lib::ClipperD clipper(6);
            clipper.AddSubject({hexagon}); clipper.AddClip(hexJob.hardDomains[domain]);
            Clipper2Lib::PolyTreeD tree;
            if (!clipper.Execute(Clipper2Lib::ClipType::Intersection,
                Clipper2Lib::FillRule::NonZero, tree)) return 0;
            std::vector<Paths> clipped;
            collectPolygons(tree, clipped);
            for (auto& polygon : clipped) {
                const double area = std::abs(Clipper2Lib::Area(polygon));
                if (area <= 1e-12) continue;
                Piece piece;
                piece.paths = std::move(polygon);
                const auto id = static_cast<std::uint32_t>(atoms.size());
                for (const auto& ring : piece.paths) for (std::size_t i = 0; i < ring.size(); ++i) {
                    const auto a = ring[i], b = ring[(i + 1) % ring.size()];
                    bool latticeSide = false;
                    for (int side = 0; side < 6; ++side) {
                        const auto start = hexagon[side], end = hexagon[(side + 1) % 6];
                        const double dx = end.x - start.x, dy = end.y - start.y;
                        const double length = std::hypot(dx, dy), squared = length * length;
                        if (std::abs(cross(start, end, a)) > length * 2 / scale ||
                            std::abs(cross(start, end, b)) > length * 2 / scale) continue;
                        const double ta = ((a.x - start.x) * dx + (a.y - start.y) * dy) / squared;
                        const double tb = ((b.x - start.x) * dx + (b.y - start.y) * dy) / squared;
                        const double lo = std::max(0.0, std::min(ta, tb));
                        const double hi = std::min(1.0, std::max(ta, tb));
                        if (hi - lo <= .25 / (scale * length)) continue;
                        piece.sides[side].push_back({lo, hi});
                        latticeSide = true;
                    }
                    if (!latticeSide) {
                        auto first = keyOf(a), second = keyOf(b);
                        if (second < first) std::swap(first, second);
                        cutSides[{slot, {first, second}}].push_back(id);
                    }
                }
                auto center = centerOf(slot);
                center.x = std::clamp(center.x, hexJob.x + 1e-9, hexJob.x + hexJob.width - 1e-9);
                center.y = std::clamp(center.y, hexJob.y + 1e-9, hexJob.y + hexJob.height - 1e-9);
                const auto root = hexJob.owners[slot];
                const auto seed = root >= 0 && hexJob.ownerDomains[root] == domain &&
                    pointInEvenOddDomain(center, piece.paths) ? root : -1;
                bool complete = piece.paths.size() == 1 && piece.paths[0].size() == 6;
                if (complete) for (const auto& point : piece.paths[0]) {
                    const auto key = keyOf(point);
                    bool found = false;
                    for (const auto& vertex : hexagon) {
                        const auto other = keyOf(vertex);
                        if (key.x == other.x && key.y == other.y) { found = true; break; }
                    }
                    if (!found) { complete = false; break; }
                }
                const auto pieceId = complete ? -1 : static_cast<std::int32_t>(pieces.size());
                if (!complete) pieces.push_back(std::move(piece));
                addAtom({slot, domain, seed, -1, pieceId, area});
            }
        }
    }
    if (atoms.empty()) return 0;
    std::vector<Edge> edges;
    const std::vector<Span> fullSide {{0.0, 1.0}};
    const auto spansOf = [&](const Atom& atom, int side) -> const std::vector<Span>& {
        return atom.piece < 0 ? fullSide : pieces[atom.piece].sides[side];
    };
    const auto visitSlot = [&](std::uint32_t slot, const auto& visit) {
        const auto split = splitSlots.find(slot);
        if (split != splitSlots.end()) for (const auto id : split->second) visit(id);
        else if (slotFirst[slot] >= 0) visit(static_cast<std::uint32_t>(slotFirst[slot]));
    };
    // ③ 只遍历规则格的六邻居，交叠双方保留下来的格边区间；正长度接触才建边。
    // 反向边参数使用1-t对齐，避免把两侧裁片的不同区间误认为相连。
    for (std::uint32_t id = 0; id < atoms.size(); ++id) {
        const auto& atom = atoms[id];
        for (int side = 0; side < 6; ++side) {
            const auto neighbor = neighborOf(atom.slot, side);
            if (neighbor < 0 || spansOf(atom, side).empty()) continue;
            visitSlot(static_cast<std::uint32_t>(neighbor), [&](std::uint32_t otherId) {
                if (otherId <= id) return;
                const auto& other = atoms[otherId];
                double overlap = 0, first = 1, last = 0;
                for (const auto& a : spansOf(atom, side))
                    for (const auto& b : spansOf(other, (side + 3) % 6)) {
                        const double lo = std::max(a.first, 1 - b.second);
                        const double hi = std::min(a.second, 1 - b.first);
                        if (hi > lo) { overlap += hi - lo; first = std::min(first, lo); last = std::max(last, hi); }
                    }
                if (overlap * hexJob.radius > .25 / scale) {
                    const auto hexagon = hexagonOf(atom.slot);
                    const auto a = hexagon[side], b = hexagon[(side + 1) % 6];
                    edges.push_back({id, otherId, atom.domain == other.domain ? 0u : 3u,
                        overlap * hexJob.radius,
                        {a.x + (b.x - a.x) * first, a.y + (b.y - a.y) * first},
                        {a.x + (b.x - a.x) * last, a.y + (b.y - a.y) * last}});
                }
            });
        }
    }
    for (const auto& [key, uses] : cutSides)
        for (std::size_t i = 0; i < uses.size(); ++i) for (std::size_t j = i + 1; j < uses.size(); ++j)
            if (atoms[uses[i]].domain != atoms[uses[j]].domain) {
                const auto& segment = key.second;
                edges.push_back({uses[i], uses[j], 3u,
                    std::hypot(static_cast<double>(segment.first.x - segment.second.x),
                        static_cast<double>(segment.first.y - segment.second.y)) / scale,
                    {segment.first.x / scale, segment.first.y / scale},
                    {segment.second.x / scale, segment.second.y / scale}});
            }

    // CSR adjacency for the actual clipped atom graph. Hard edges never take
    // part in ownership propagation or in same-owner connected components.
    std::vector<std::size_t> offsets(atoms.size() + 1, 0);
    for (const auto& edge : edges) if (edge.rank == 0) { ++offsets[edge.first + 1]; ++offsets[edge.second + 1]; }
    std::partial_sum(offsets.begin(), offsets.end(), offsets.begin());
    auto cursors = offsets;
    std::vector<std::uint32_t> neighbors(offsets.back());
    for (const auto& edge : edges) if (edge.rank == 0) {
        neighbors[cursors[edge.first]++] = edge.second;
        neighbors[cursors[edge.second]++] = edge.first;
    }
    for (const auto& [domain, owner] : hexJob.boundaryOnlyOwners) {
        std::int32_t best = -1;
        for (std::uint32_t id = 0; id < atoms.size(); ++id)
            if (atoms[id].domain == domain && (best < 0 || atoms[id].area > atoms[best].area)) best = id;
        if (best >= 0) atoms[best].initial = static_cast<std::int32_t>(owner);
    }
    // ④ 每个初始owner只保留面积最大的同owner连通分量作为传播根，
    // 其余分离碎片不因同名owner而获得虚拟连接；传播只能走rank=0的真实图边。
    struct Core { std::int32_t owner; double area; };
    std::vector<Core> cores;
    std::vector<std::int32_t> component(atoms.size(), -1), bestCore(hexJob.ownerCount, -1);
    std::deque<std::uint32_t> queue;
    for (std::uint32_t start = 0; start < atoms.size(); ++start) {
        const auto owner = atoms[start].initial;
        if (owner < 0 || component[start] >= 0) continue;
        const auto id = static_cast<std::int32_t>(cores.size());
        double area = 0;
        component[start] = id; queue.push_back(start);
        while (!queue.empty()) {
            const auto current = queue.front(); queue.pop_front(); area += atoms[current].area;
            for (auto i = offsets[current]; i < offsets[current + 1]; ++i) {
                const auto next = neighbors[i];
                if (component[next] < 0 && atoms[next].initial == owner) {
                    component[next] = id; queue.push_back(next);
                }
            }
        }
        cores.push_back({owner, area});
        if (bestCore[owner] < 0 || area > cores[bestCore[owner]].area) bestCore[owner] = id;
    }
    for (std::uint32_t id = 0; id < atoms.size(); ++id)
        if (atoms[id].initial >= 0 && component[id] == bestCore[atoms[id].initial]) {
            atoms[id].owner = atoms[id].initial; queue.push_back(id);
        }
    const auto flood = [&]() {
        while (!queue.empty()) {
            const auto id = queue.front(); queue.pop_front();
            for (auto i = offsets[id]; i < offsets[id + 1]; ++i) {
                const auto next = neighbors[i];
                if (atoms[next].owner >= 0) continue;
                atoms[next].owner = atoms[id].owner; queue.push_back(next);
            }
        }
    };
    flood();
    // 没有任何根能够到达的组件独立分配owner，不能跨域硬边或跳到最近地块。
    for (std::uint32_t id = 0; id < atoms.size(); ++id) if (atoms[id].owner < 0) {
        atoms[id].owner = static_cast<std::int32_t>(hexJob.ownerCount++);
        hexJob.ownerDomains.push_back(atoms[id].domain);
        queue.push_back(id); flood();
    }

    // Full interior hexes are contoured cheaply; clipped boundary polygons are
    // unioned into those contours on exactly the same lattice precision.
    struct Segment { GraphNodeKey first, second; };
    std::vector<std::vector<Segment>> ownerSegments(hexJob.ownerCount);
    std::vector<Paths> ownerPaths(hexJob.ownerCount);
    for (const auto& atom : atoms) {
        if (atom.piece >= 0) {
            const auto& paths = pieces[atom.piece].paths;
            ownerPaths[atom.owner].insert(ownerPaths[atom.owner].end(), paths.begin(), paths.end());
            continue;
        }
        const auto hexagon = hexagonOf(atom.slot);
        for (int side = 0; side < 6; ++side) {
            const auto neighbor = neighborOf(atom.slot, side);
            const auto next = neighbor < 0 ? -1 : slotFirst[neighbor];
            if (next >= 0 && !splitSlots.contains(neighbor) && atoms[next].piece < 0 &&
                atoms[next].owner == atom.owner) continue;
            ownerSegments[atom.owner].push_back({keyOf(hexagon[side]), keyOf(hexagon[(side + 1) % 6])});
        }
    }
    std::vector<std::vector<Paths>> ownerPolygons(hexJob.ownerCount);
    for (std::uint32_t owner = 0; owner < hexJob.ownerCount; ++owner) {
        const auto& segments = ownerSegments[owner];
        std::multimap<GraphNodeKey, std::size_t> outgoing;
        for (std::size_t i = 0; i < segments.size(); ++i) outgoing.emplace(segments[i].first, i);
        std::vector<bool> used(segments.size(), false);
        for (std::size_t start = 0; start < segments.size(); ++start) {
            if (used[start]) continue;
            Path path;
            auto current = start;
            const auto origin = segments[start].first;
            for (std::size_t guard = 0; guard <= segments.size(); ++guard) {
                if (used[current]) break;
                used[current] = true;
                const auto& segment = segments[current];
                path.push_back({segment.first.x / scale, segment.first.y / scale});
                if (segment.second.x == origin.x && segment.second.y == origin.y) break;
                const auto range = outgoing.equal_range(segment.second);
                auto next = range.second;
                for (auto item = range.first; item != range.second; ++item)
                    if (!used[item->second]) { next = item; break; }
                if (next == range.second) return 0;
                current = next->second;
            }
            if (path.size() >= 3) ownerPaths[owner].push_back(std::move(path));
        }
        if (ownerPaths[owner].empty()) continue;
        Clipper2Lib::ClipperD merger(6); merger.AddSubject(ownerPaths[owner]);
        Clipper2Lib::PolyTreeD tree;
        if (!merger.Execute(Clipper2Lib::ClipType::Union, Clipper2Lib::FillRule::NonZero, tree)) return 0;
        collectPolygons(tree, ownerPolygons[owner]);
    }
    // ⑤ 先编码显示多边形，再按原子边聚合逻辑邻接；同owner内部边不输出为逻辑链接。
    result.clear(); result.push_back(hexJob.ownerCount);
    for (const auto& polygons : ownerPolygons) appendPolygons(polygons);
    std::map<std::pair<std::uint32_t, std::uint32_t>, std::pair<double, std::uint32_t>> adjacency;
    for (const auto& edge : edges) {
        const auto a = atoms[edge.first].owner, b = atoms[edge.second].owner;
        if (a == b) continue;
        auto& item = adjacency[{static_cast<std::uint32_t>(std::min(a, b)),
            static_cast<std::uint32_t>(std::max(a, b))}];
        item.first += edge.length; item.second = edge.rank;
    }
    result.push_back(adjacency.size());
    for (const auto& [owners, item] : adjacency) {
        result.push_back(owners.first); result.push_back(owners.second);
        result.push_back(item.first); result.push_back(item.second);
    }
    // ⑥ 内缩候选只来自完整Hex，且周围六格也完整、同域；外点的两侧owner均不同于自身。
    // 输出顶点、中心及两侧owner供前端筛选处理，不在这里移动任何点。
    struct Inset { std::uint32_t owner, first, second; double x, y, cx, cy; };
    std::vector<Inset> inset;
    for (const auto& atom : atoms) {
        if (atom.piece >= 0) continue;
        std::int32_t adjacent[6]; bool whole = true;
        for (int side = 0; side < 6; ++side) {
            const auto slot = neighborOf(atom.slot, side);
            const auto id = slot < 0 ? -1 : slotFirst[slot];
            if (id < 0 || splitSlots.contains(slot) || atoms[id].piece >= 0 || atoms[id].domain != atom.domain)
                whole = false;
            adjacent[side] = id < 0 ? -1 : atoms[id].owner;
        }
        if (!whole) continue;
        const auto hexagon = hexagonOf(atom.slot);
        const auto center = centerOf(atom.slot);
        for (int corner = 0; corner < 6; ++corner)
            if (adjacent[corner] != atom.owner && adjacent[(corner + 5) % 6] != atom.owner)
                inset.push_back({static_cast<std::uint32_t>(atom.owner),
                    static_cast<std::uint32_t>(adjacent[corner]), static_cast<std::uint32_t>(adjacent[(corner + 5) % 6]),
                    hexagon[corner].x, hexagon[corner].y, center.x, center.y});
    }
    result.push_back(inset.size());
    for (const auto& item : inset) {
        result.push_back(item.owner); result.push_back(item.first); result.push_back(item.second);
        result.push_back(item.x); result.push_back(item.y); result.push_back(item.cx); result.push_back(item.cy);
    }
    // ⑦ 原子协议版本4：携带规则格参数、裁片几何及显式原子边。
    // componentIndex 只定位输出polygon组件，不以其几何重建拓扑。
    result.push_back(4.0);
    result.push_back(hexJob.x); result.push_back(hexJob.y);
    result.push_back(hexJob.width); result.push_back(hexJob.height);
    result.push_back(hexJob.radius); result.push_back(hexJob.columnStep); result.push_back(hexJob.rowStep);
    result.push_back(hexJob.columns); result.push_back(hexJob.rows);
    result.push_back(atoms.size());
    for (std::uint32_t id = 0; id < atoms.size(); ++id) {
        const auto& atom = atoms[id]; const auto center = centerOf(atom.slot);
        std::uint32_t componentIndex = 0;
        if (ownerPolygons[atom.owner].size() > 1) {
            const Paths shape = atom.piece < 0 ? Paths{hexagonOf(atom.slot)} : pieces[atom.piece].paths;
            double bestArea = -1;
            for (std::uint32_t i = 0; i < ownerPolygons[atom.owner].size(); ++i) {
                Clipper2Lib::ClipperD clipper(6); clipper.AddSubject(shape);
                clipper.AddClip(ownerPolygons[atom.owner][i]); Paths intersection;
                if (!clipper.Execute(Clipper2Lib::ClipType::Intersection,
                    Clipper2Lib::FillRule::NonZero, intersection)) return 0;
                const double area = std::abs(Clipper2Lib::Area(intersection));
                if (area > bestArea) { bestArea = area; componentIndex = i; }
            }
        }
        result.push_back(id); result.push_back(atom.slot / hexJob.rows); result.push_back(atom.slot % hexJob.rows);
        result.push_back(atom.owner); result.push_back(atom.domain); result.push_back(center.x); result.push_back(center.y);
        result.push_back(atom.piece >= 0 ? 1.0 : 0.0); result.push_back(componentIndex);
        result.push_back(atom.area);
        if (atom.piece < 0) result.push_back(0.0);
        else {
            const auto& rings = pieces[atom.piece].paths;
            result.push_back(rings.size());
            for (const auto& ring : rings) {
                result.push_back(ring.size());
                for (const auto& point : ring) { result.push_back(point.x); result.push_back(point.y); }
            }
        }
    }
    result.push_back(edges.size());
    for (const auto& edge : edges) {
        result.push_back(edge.first); result.push_back(edge.second); result.push_back(edge.rank); result.push_back(edge.length);
        result.push_back(edge.rank > 0 ? 1.0 : 0.0);
        if (edge.rank > 0) {
            result.push_back(edge.a.x); result.push_back(edge.a.y);
            result.push_back(edge.b.x); result.push_back(edge.b.y);
        }
    }
    hexJob = {};
    return 1;
}
