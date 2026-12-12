// Explicit persistent-Hex graph partitioning. Positions guide seed placement
// and the user cut; they never create adjacency or bridge separate islands.
/** 按持久碎片图拆分，不增删原节点或推断新邻接。
 * 输入 double 序列：[n, m, requested, cutCount, n组(x,y,保留字段),
 * m组(端点索引a,b), cutCount组(x,y), 可选随机种子, 可选variation]。
 * 中心点只指导选种/切线判交；n组记录的第三项本函数跳过，配额按节点数计算。
 * 成功返回1，result=[n, requested, 每节点标签...]，标签从0开始。
 * -1=数据/端点无效，-2=原连通分量多于请求数，-3=节点不足，
 * -4=手工切线形成的组件数不等于请求数。失败时调用方不得消费旧 result。
 */
int partitionHexGraph(const double* values, std::size_t length) {
    if (!values || length < 4) return -1;
    const auto n = static_cast<std::size_t>(values[0]);
    const auto m = static_cast<std::size_t>(values[1]);
    const auto requested = static_cast<std::size_t>(values[2]);
    const auto cutCount = static_cast<std::size_t>(values[3]);
    const auto expected=4+n*3+m*2+cutCount*2;
    if (!n || !requested || length<expected || length>expected+2) return -1;
    std::uint32_t randomState=length>expected?static_cast<std::uint32_t>(values[expected]):1u;
    if(!randomState)randomState=1;
    if (requested > n) return -3;
    std::size_t cursor = 4;
    std::vector<Point> centers(n), cut(cutCount);
    for (std::size_t i=0;i<n;++i) {
        centers[i] = {values[cursor],values[cursor+1]};
        cursor += 3;
    }
    const auto edgeStart=cursor; cursor += m*2;
    for (auto& p:cut) { p={values[cursor],values[cursor+1]}; cursor+=2; }
    const auto crosses = [&](Point a,Point b) {
        const auto orient=[](Point a,Point b,Point p) {
            return (b.x-a.x)*(p.y-a.y)-(b.y-a.y)*(p.x-a.x);
        };
        for (std::size_t j=1;j<cut.size();++j) {
            const auto c=cut[j-1],d=cut[j];
            if (std::max(a.x,b.x)<std::min(c.x,d.x) || std::max(c.x,d.x)<std::min(a.x,b.x) ||
                std::max(a.y,b.y)<std::min(c.y,d.y) || std::max(c.y,d.y)<std::min(a.y,b.y)) continue;
            const auto ac=orient(a,b,c),ad=orient(a,b,d),ca=orient(c,d,a),cb=orient(c,d,b);
            if (((ac<=0 && ad>=0)||(ad<=0 && ac>=0)) &&
                ((ca<=0 && cb>=0)||(cb<=0 && ca>=0)) &&
                (std::abs(ac)+std::abs(ad)+std::abs(ca)+std::abs(cb)>1e-15)) return true;
        }
        return false;
    };
    // 切线仅删除输入图中被中心连线穿过的边，绝不通过空间距离添加边。
    // 因此不相连的岛屿不会被选种或坐标判定“接起来”。
    std::vector<std::vector<std::size_t>> graph(n);
    for (std::size_t i=0;i<m;++i) {
        const auto a=static_cast<std::size_t>(values[edgeStart+i*2]);
        const auto b=static_cast<std::size_t>(values[edgeStart+i*2+1]);
        if (a>=n || b>=n) return -1;
        if (cutCount && crosses(centers[a],centers[b])) continue;
        graph[a].push_back(b);graph[b].push_back(a);
    }
    // 先 BFS 得到真实组件；手工切割直接以组件为最终分组，不再运行自动生长。
    std::vector<int> component(n,-1),labels(n,-1);
    std::vector<std::vector<std::size_t>> components;
    for (std::size_t start=0;start<n;++start) {
        if (component[start]>=0) continue;
        const auto id=static_cast<int>(components.size());
        std::vector<std::size_t> nodes{start};component[start]=id;
        for (std::size_t head=0;head<nodes.size();++head) for (const auto next:graph[nodes[head]])
            if (component[next]<0) {component[next]=id;nodes.push_back(next);}
        components.push_back(std::move(nodes));
    }
    if (cutCount && components.size()!=requested) return -4;
    if (components.size()>requested) return -2;
    if (cutCount) {
        labels=component;
    } else {
        // 每组件至少一组，剩余名额优先给“节点数/已有名额”最大的组件。
        // 单个组件的组数不能超过节点数，保证后续每组非空。
        std::vector<std::size_t> counts(components.size(),1);
        std::priority_queue<std::pair<double,std::size_t>> allocation;
        for(std::size_t i=0;i<components.size();++i)if(components[i].size()>1)allocation.emplace(components[i].size(),i);
        for(auto total=components.size();total<requested;++total) {
            if(allocation.empty())return -3;
            const auto id=allocation.top().second;allocation.pop();++counts[id];
            if(counts[id]<components[id].size())allocation.emplace(static_cast<double>(components[id].size())/counts[id],id);
        }
        const double variation=length>expected+1?std::clamp(values[expected+1],0.0,1.0):0;
        labels=compactHexGroups(centers,graph,components,counts,variation,randomState);
    }
    result.clear();result.push_back(n);result.push_back(requested);
    for (const auto label:labels) result.push_back(label);
    return 1;
}
