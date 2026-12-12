// Compact graph regions: spatial seeds, a bounded indexed frontier, then
// connectivity-preserving boundary transfers toward random size quotas.
/** 在已知连通组件内生成紧凑分组；返回每节点的全局组标签，长度等于 centers.size()。
 * centers 仅用于空间评分，graph 才是权威邻接；components 必须完整覆盖节点，
 * counts 与组件一一对应且满足 1 <= counts[i] <= components[i].size()。
 * 调用方负责这些前置条件及 variation 的范围（通常0..1）。
 * 配额按碎片数量随机分配；连通性和紧凑性优先，最终大小不保证精确达到配额。
 * 本函数不修改输入图、坐标或组件；相同输入/种子可复现结果。
 */
std::vector<int> compactHexGroups(const std::vector<Point>& centers,
    const std::vector<std::vector<std::size_t>>& graph,
    const std::vector<std::vector<std::size_t>>& components,
    const std::vector<std::size_t>& counts, double variation, std::uint32_t randomState) {
    const auto n=centers.size();if(!randomState)randomState=1;
    const auto random=[&](){randomState^=randomState<<13;randomState^=randomState>>17;randomState^=randomState<<5;
        return static_cast<double>(randomState)/4294967296.0;};
    const auto hash=[](std::int64_t x,std::int64_t y,std::uint32_t salt){
        auto h=static_cast<std::uint32_t>(x)*0x9e3779b9u^static_cast<std::uint32_t>(y)*0x85ebca6bu^salt;
        h^=h>>16;h*=0x7feb352du;h^=h>>15;h*=0x846ca68bu;h^=h>>16;
        return static_cast<double>(h)/4294967296.0;};
    const auto noise=[&](double x,double y,std::uint32_t salt){
        const auto ix=static_cast<std::int64_t>(std::floor(x)),iy=static_cast<std::int64_t>(std::floor(y));
        double u=x-ix,v=y-iy;u=u*u*(3-2*u);v=v*v*(3-2*v);
        return (hash(ix,iy,salt)*(1-u)+hash(ix+1,iy,salt)*u)*(1-v)+
            (hash(ix,iy+1,salt)*(1-u)+hash(ix+1,iy+1,salt)*u)*v;
    };
    // 带反向位置表的最小堆：每节点最多一个堆项，改善优先级时原地上浮。
    // 避免普通优先队列反复插入旧项造成大图内存膨胀。
    std::vector<int> labels(n,-1);
    std::vector<bool> settled(n,false),isSeed(n,false);
    std::vector<double> priority(n,std::numeric_limits<double>::infinity());
    std::vector<std::size_t> position(n,n),heap,seeds,targets,sizes;
    std::vector<std::uint32_t> salts;
    std::vector<double> wavelengths;
    const auto less=[&](std::size_t a,std::size_t b){return priority[a]<priority[b]||
        (priority[a]==priority[b]&&a<b);};
    const auto swapHeap=[&](std::size_t a,std::size_t b){std::swap(heap[a],heap[b]);position[heap[a]]=a;position[heap[b]]=b;};
    const auto update=[&](std::size_t node){
        if(position[node]==n){position[node]=heap.size();heap.push_back(node);}
        auto i=position[node];while(i){const auto p=(i-1)/2;if(!less(heap[i],heap[p]))break;swapHeap(i,p);i=p;}
    };
    const auto pop=[&](){
        const auto node=heap.front();swapHeap(0,heap.size()-1);heap.pop_back();position[node]=n;
        std::size_t i=0;while(i<heap.size()){
            const auto a=i*2+1,b=a+1;auto best=i;
            if(a<heap.size()&&less(heap[a],heap[best]))best=a;
            if(b<heap.size()&&less(heap[b],heap[best]))best=b;
            if(best==i)break;swapHeap(i,best);i=best;
        }return node;
    };
    // ① 组件内最远点选种，候选数有上限；缓存最近 seed 距离，避免全量两两比较。
    // variation 不参与选种，调随机强度时不会重新抽出另一套分区布局。
    for(std::size_t c=0;c<components.size();++c){
        const auto& nodes=components[c];const auto k=counts[c];
        const auto base=seeds.size();
        const auto candidateCount=std::min(nodes.size(),std::max(k,std::min<std::size_t>(65536,std::max<std::size_t>(256,k*16))));
        std::vector<std::size_t> candidates(candidateCount);
        std::vector<double> nearest(candidateCount,std::numeric_limits<double>::infinity());
        for(std::size_t i=0;i<candidateCount;++i)candidates[i]=nodes[i*nodes.size()/candidateCount];
        auto seed=nodes[static_cast<std::size_t>(random()*nodes.size())%nodes.size()];
        for(std::size_t part=0;part<k;++part){
            seeds.push_back(seed);isSeed[seed]=true;salts.push_back(static_cast<std::uint32_t>(random()*4294967295.0));
            double best=-1;auto next=seed;
            for(std::size_t i=0;i<candidateCount;++i){const auto node=candidates[i];
                const double dx=centers[node].x-centers[seed].x,dy=centers[node].y-centers[seed].y;
                nearest[i]=std::min(nearest[i],dx*dx+dy*dy);
                // Changing intensity must not move a seed to another equally
                // distant corner and cascade into a completely new layout.
                const double score=nearest[i];
                if(!isSeed[node]&&score>best){best=score;next=node;}
            }
            if(part+1<k&&next==seed)for(const auto node:nodes)if(!isSeed[node]){next=node;break;}
            seed=next;
        }
        // 权重在0.8..1.2之间；二分极端组合对应约40:60，至少为每个剩余组留一个节点。
        double weightSum=0;std::vector<double> weights(k);
        for(auto& weight:weights){weight=.8+.4*random();weightSum+=weight;}
        auto remaining=nodes.size();double remainingWeight=weightSum;
        double neighborDistance=0;std::size_t sampleCount=0;
        for(std::size_t i=0;i<std::min<std::size_t>(128,nodes.size());++i){const auto node=nodes[i*nodes.size()/std::min<std::size_t>(128,nodes.size())];
            for(const auto other:graph[node]){neighborDistance+=std::hypot(centers[node].x-centers[other].x,centers[node].y-centers[other].y);++sampleCount;}}
        const double spacing=sampleCount?std::max(1e-6,neighborDistance/sampleCount):1;
        for(std::size_t part=0;part<k;++part){
            const auto target=part+1==k?remaining:std::clamp(static_cast<std::size_t>(std::llround(remaining*weights[part]/remainingWeight)),
                std::size_t{1},remaining-(k-part-1));
            targets.push_back(target);sizes.push_back(0);remaining-=target;remainingWeight-=weights[part];
            wavelengths.push_back(spacing*std::sqrt(static_cast<double>(nodes.size())/k)*1.3);
        }
    }
    // ② 从固定 seed 沿输入图推进。只有已出堆节点才能扩展，seed 不被覆盖，
    // 新节点经实际图边加入已有组；空间距离和低频噪声只影响扩展优先级。
    const auto grow=[&](double intensity){
        std::fill(labels.begin(),labels.end(),-1);std::fill(settled.begin(),settled.end(),false);
        std::fill(isSeed.begin(),isSeed.end(),false);std::fill(position.begin(),position.end(),n);
        std::fill(priority.begin(),priority.end(),std::numeric_limits<double>::infinity());
        std::fill(sizes.begin(),sizes.end(),0);heap.clear();
        for(std::size_t i=0;i<seeds.size();++i){const auto node=seeds[i];
            isSeed[node]=true;labels[node]=static_cast<int>(i);priority[node]=0;update(node);}
        while(!heap.empty()){
            const auto node=pop();settled[node]=true;const auto label=labels[node];++sizes[label];
            for(const auto next:graph[node])if(!settled[next]&&!isSeed[next]){
                const auto seed=seeds[label];const double dx=centers[next].x-centers[seed].x,dy=centers[next].y-centers[seed].y;
                const double field=intensity>0?noise(centers[next].x/wavelengths[label],centers[next].y/wavelengths[label],salts[label]):.5;
                const double score=(dx*dx+dy*dy+1e-12)/targets[label]*(1+intensity*(field-.5));
                if(score<priority[next]){priority[next]=score;labels[next]=label;update(next);}
            }
        }
    };
    // Relax spatial seeds before applying any noise. This improves size and
    // compactness without letting the intensity knob change the seed layout.
    // ③ 先做无噪声生长和至多四轮质心松弛，再按用户强度做最终生长。
    grow(0);
    for(int pass=0;pass<4&&seeds.size()>1;++pass){
        std::vector<Point> sums(seeds.size(),{0,0});
        for(std::size_t node=0;node<n;++node){sums[labels[node]].x+=centers[node].x;sums[labels[node]].y+=centers[node].y;}
        for(std::size_t i=0;i<seeds.size();++i){sums[i].x/=sizes[i];sums[i].y/=sizes[i];}
        std::vector<double> best(seeds.size(),std::numeric_limits<double>::infinity());
        auto nextSeeds=seeds;
        for(std::size_t node=0;node<n;++node){const auto owner=labels[node];
            const double dx=centers[node].x-sums[owner].x,dy=centers[node].y-sums[owner].y,score=dx*dx+dy*dy;
            if(score<best[owner]){best[owner]=score;nextSeeds[owner]=node;}}
        if(nextSeeds==seeds)break;seeds=std::move(nextSeeds);grow(0);
    }
    if(variation>0)grow(variation);
    // Each proposed transfer is checked before relabeling. Removing a cut
    // vertex or the last member is forbidden; receiving cells share a real edge.
    std::vector<std::uint32_t> visited(n,0);std::uint32_t stamp=0;
    std::vector<std::size_t> queue,order(n);std::iota(order.begin(),order.end(),0);
    // 模拟删除单个候选节点：其同组邻居必须能绕开它互相到达。
    // 在组本来连通的前提下，这等价于检查该节点不是割点；不先改标签再回退。
    // 访问时间戳避免每次 BFS 都清空整张图的标记数组。
    const auto removable=[&](std::size_t node){
        const auto owner=labels[node];std::vector<std::size_t> frontier;
        for(const auto next:graph[node])if(labels[next]==owner&&std::find(frontier.begin(),frontier.end(),next)==frontier.end())frontier.push_back(next);
        if(frontier.size()<2)return true;
        if(++stamp==0){std::fill(visited.begin(),visited.end(),0);++stamp;}
        queue.clear();queue.push_back(frontier.front());visited[frontier.front()]=stamp;
        auto pending=frontier.size()-1;
        for(std::size_t head=0;head<queue.size()&&pending;++head)for(const auto next:graph[queue[head]])
            if(next!=node&&labels[next]==owner&&visited[next]!=stamp){
                visited[next]=stamp;queue.push_back(next);
                if(std::find(frontier.begin()+1,frontier.end(),next)!=frontier.end())--pending;
            }
        return pending==0;
    };
    // ④ 最多32轮平衡：只转移非seed、非最后成员的边界节点。
    // 受体必须有真实邻接；接触数规则抑制更长边界和单节点细指，
    // removable 在提交标签前保护供体连通性，无可行改进就停止。
    for(int pass=0;pass<32;++pass){
        for(std::size_t i=order.size();i>1;--i)std::swap(order[i-1],order[static_cast<std::size_t>(random()*i)%i]);
        std::size_t changed=0;
        for(const auto node:order){
            if(isSeed[node])continue;const auto owner=labels[node];if(sizes[owner]<=1)continue;
            const auto excess=static_cast<std::int64_t>(sizes[owner])-static_cast<std::int64_t>(targets[owner]);
            int ownContacts=0;for(const auto adjacent:graph[node])ownContacts+=labels[adjacent]==owner;
            int best=-1;double bestScore=-1e100;
            for(const auto next:graph[node]){const auto other=labels[next];if(other==owner)continue;
                const auto otherExcess=static_cast<std::int64_t>(sizes[other])-static_cast<std::int64_t>(targets[other]);
                if(excess-otherExcess<=1)continue;
                int contacts=0;for(const auto adjacent:graph[node])contacts+=labels[adjacent]==other;
                // Count balancing is a soft objective. Never buy a better
                // quota by adding perimeter or a one-cell outward finger.
                if(contacts<ownContacts||(contacts<2&&ownContacts>1))continue;
                const double score=(excess-otherExcess)*8.0+contacts;
                if(score>bestScore){bestScore=score;best=other;}
            }
            if(best>=0&&removable(node)){--sizes[owner];++sizes[best];labels[node]=best;++changed;}
        }
        if(!changed)break;
    }
    return labels;
}
