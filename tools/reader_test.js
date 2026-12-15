// Run: npm i jsdom && node tools/reader_test.js
const {JSDOM}=require('jsdom');const fs=require('fs');
const script=fs.readFileSync(__dirname+'/../Meridian.Core/Scripts/reader-extract.js','utf8');
const para=(s)=>`<p>${s} `+'Sourdough starters need regular feeding, a warm spot, and patience, because wild yeast and bacteria take days to settle into a stable rhythm. '.repeat(2)+'</p>';
const html=`<html lang="en"><head><title>Bread Guide</title><meta name="author" content="Ann Baker"><meta property="og:site_name" content="Crumb"></head><body>
<nav><a href=#>Home</a><a href=#>About</a><a href=#>Shop</a></nav>
<div class="sidebar"><ul>${'<li><a href=#>Trending link number</a></li>'.repeat(15)}</ul></div>
<div class="post"><h1>How to keep a starter alive</h1>${para('First,')}${para('Second,')}${para('Third,')}</div>
<footer><p>Copyright and legal text that is long enough to count as a paragraph but lives in the footer element area.</p></footer>
<script>var x=1</script></body></html>`;
const dom=new JSDOM(html,{url:'https://crumb.example/post',runScripts:'outside-only'});
const out=dom.window.eval(script);const r=JSON.parse(out);
console.log(r.title,'|',r.byline,'|',r.siteName,'|',r.lang,'|',r.url,'|words',r.wordCount);
const ok=r.text.includes('How to keep a starter alive')&&r.text.includes('Third,')&&!r.text.includes('Trending link')&&!r.text.includes('Copyright')&&!r.text.includes('Home');
console.log(ok?'PASS reader isolates article, drops nav/sidebar/footer':'FAIL');process.exit(ok?0:1);
