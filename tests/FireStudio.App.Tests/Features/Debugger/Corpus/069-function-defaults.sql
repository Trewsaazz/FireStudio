-- run: select pad_name('ab') from rdb$database
create function pad_name (s varchar(20), width integer = 6, fill char(1) default '*') returns varchar(40)
as
declare variable r varchar(40);
begin
  r = s;
  while (char_length(r) < width) do
    r = r || fill;
  return r;
end
