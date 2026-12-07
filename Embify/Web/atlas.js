define([], function () {
    'use strict';
    return function Atlas(view) {
        const el = selector => view.querySelector(selector);
        const canvas = el('canvas'), ctx = canvas.getContext('2d');
        const palette = ['#a7e9bc','#ffb99e','#9ccfff','#e1b1fd','#f2d586','#75dcd4'];
        let all = [], matches = [], colors = new Map(), selected, limit = 30;
        let zoom = 1, dx = 0, dy = 0, centerX = 0, centerY = 0, spanX = 1, spanY = 1;
        let pixels = [], drag, frame, generation = 0;
        const observe = new ResizeObserver(draw);
        function draw() {
            cancelAnimationFrame(frame);
            frame = requestAnimationFrame(() => {
                const w = canvas.clientWidth, h = canvas.clientHeight;
                if (!w || !h) return;
                const dpi = window.devicePixelRatio || 1;
                canvas.width = Math.round(w*dpi); canvas.height = Math.round(h*dpi);
                ctx.scale(dpi,dpi);
                ctx.strokeStyle = '#ffffff12'; ctx.beginPath();
                for(let x = (w/2+dx)%40; x<w; x+=40){ ctx.moveTo(x,0); ctx.lineTo(x,h); }
                for(let y = (h/2+dy)%40; y<h; y+=40){ ctx.moveTo(0,y); ctx.lineTo(w,y); }
                ctx.stroke();
                const scale = Math.min((w-46)/spanX,(h-46)/spanY)*zoom;
                pixels = matches.map(p => ({p,x:w/2+dx+(p.X-centerX)*scale,y:h/2+dy-(p.Y-centerY)*scale}));
                for(const {p,x,y} of pixels) {
                    ctx.fillStyle = colors.get(p.Genre) || '#96a3aa';
                    ctx.beginPath(); ctx.arc(x,y,matches.length>2000?2.2:4,0,2*Math.PI); ctx.fill();
                }
                const mark = pixels.find(dot => dot.p === selected);
                if(mark){ctx.strokeStyle='#fff';ctx.lineWidth=2;ctx.beginPath();ctx.arc(mark.x,mark.y,9,0,2*Math.PI);ctx.stroke();}
            });
        }
        function choose(p) {
            selected=p;
            el('.detail strong').textContent=p ? p.Name : 'Select a track';
            el('.detail small').textContent=p ? [p.Artist,p.Album,p.Genre].filter(Boolean).join(' · ') : 'Click a point or choose a search result.';
            list(); draw();
        }
        function list(){
            const results=el('.results'); results.replaceChildren();
            for(const p of matches.slice(0,limit)){
                const btn=document.createElement('button'), artist=document.createElement('small');
                btn.textContent=p.Name; artist.textContent=p.Artist; btn.append(artist);
                btn.setAttribute('aria-pressed',String(p===selected));
                btn.onclick=()=>{choose(p); const same=results.querySelector('[aria-pressed=true]'); if(same)same.focus({preventScroll:true});};
                results.append(btn);
            }
            if(!matches.length) results.textContent=all.length?'No matching tracks':'No indexed tracks';
            el('.more').hidden=limit>=matches.length;
        }
        function filter(){
            const term=el('input').value.trim().toLocaleLowerCase();
            matches=all.filter(p=>[p.Name,p.Artist,p.Album].some(s=>s && s.toLocaleLowerCase().includes(term)));
            limit=30; choose(matches.includes(selected)?selected:null);
        }
        function fit(){zoom=1;dx=dy=0;draw();}
        function magnify(ratio){const next=Math.max(0.5,Math.min(12,zoom*ratio));dx*=next/zoom;dy*=next/zoom;zoom=next;draw();}
        function legend(){
            const counts=new Map();
            all.forEach(p=>counts.set(p.Genre,(counts.get(p.Genre)||0)+1));
            colors=new Map([...counts.keys()].sort((a,b)=>counts.get(b)-counts.get(a)).slice(0,6).map((g,i)=>[g,palette[i]]));
            const node=el('.legend'); node.replaceChildren();
            function key(label,color){const entry=document.createElement('span'),dot=document.createElement('i');dot.style.background=color;entry.append(dot,document.createTextNode(label));node.append(entry);}
            colors.forEach((color,g)=>key(g||'Unclassified',color));
            if(counts.size>colors.size)key('Other genres','#96a3aa');
        }
        async function load(){
            const id=++generation;
            el('.status').textContent='Loading collection…';
            try {
                const data=await ApiClient.getJSON(ApiClient.getUrl('Embify/v1/Map'));
                if(id!==generation)return;
                all=data.Points || [];
                let left=Infinity,right=-Infinity,bottom=Infinity,top=-Infinity;
                all.forEach(p=>{left=Math.min(left,p.X);right=Math.max(right,p.X);bottom=Math.min(bottom,p.Y);top=Math.max(top,p.Y);});
                centerX=all.length?(left+right)/2:0;centerY=all.length?(top+bottom)/2:0;
                spanX=Math.max(1e-6,right-left);spanY=Math.max(1e-6,top-bottom);
                el('.status').textContent=all.length.toLocaleString()+' of '+data.Total.toLocaleString()+' tracks indexed';
                fit();legend();filter();
            } catch(e){if(id===generation)el('.status').textContent='Map unavailable. Check the worker installation and refresh.';}
        }
        canvas.onpointerdown=e=>{drag={x:e.clientX,y:e.clientY,dx,dy};canvas.setPointerCapture(e.pointerId);};
        canvas.onpointermove=e=>{if(drag){dx=drag.dx+e.clientX-drag.x;dy=drag.dy+e.clientY-drag.y;draw();}};
        canvas.onpointercancel=()=>{drag=null;};
        canvas.onpointerup=e=>{
            if(drag && Math.hypot(e.clientX-drag.x,e.clientY-drag.y)<5){
                const bounds=canvas.getBoundingClientRect();let best=12,hit;
                for(const dot of pixels){const d=Math.hypot(e.clientX-bounds.left-dot.x,e.clientY-bounds.top-dot.y);if(d<best){best=d;hit=dot.p;}}
                if(hit)choose(hit);
            }
            drag=null;
        };
        el('.plus').onclick=()=>magnify(1.4);el('.minus').onclick=()=>magnify(1/1.4);el('.fit').onclick=fit;
        el('input').oninput=filter;el('.more').onclick=()=>{limit+=30;list();};el('.reload').onclick=load;
        view.addEventListener('viewshow',()=>{observe.observe(canvas);load();});
        view.addEventListener('viewhide', () => {
            generation++;
            observe.disconnect();
            all = [];
            matches = [];
            pixels = [];
            el('input').value = '';
            choose(null);
            legend();
            cancelAnimationFrame(frame);
            ctx.clearRect(0, 0, canvas.width, canvas.height);
        });
    };
});
